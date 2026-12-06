using Aneed.BabyAi.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088");
builder.Services.Configure<BrainOptions>(builder.Configuration.GetSection("BabyAi"));
builder.Services.AddSingleton<MusicLobe>();
builder.Services.AddSingleton<DenseMath>();
builder.Services.AddSingleton<NativeTLex>();
builder.Services.AddSingleton<Brain>();
builder.Services.AddHealthChecks();
builder.Services.AddHttpClient("OpenAI-Luna", client => client.Timeout = TimeSpan.FromSeconds(45));
builder.Services.AddSingleton<LunaLab>();
builder.Services.AddSingleton<LabConversationStore>();
builder.Services.AddSingleton<V9Context>();
builder.Services.AddSingleton<DuetRuns>();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 32768);
var app = builder.Build();

// Intentionally loopback-only. Never expose model endpoints on the public interface by default.
var listen = app.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088";
if (!Uri.TryCreate(listen, UriKind.Absolute, out var binding) ||
    binding.Scheme != Uri.UriSchemeHttp ||
    binding.Host is not ("localhost" or "127.0.0.1" or "[::1]" or "::1"))
    throw new InvalidOperationException("BabyAi:ListenUrl must be a loopback HTTP address.");

app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions {
    ResponseWriter = (ctx, report) => ctx.Response.WriteAsJsonAsync(new { service = "ANEED Baby AI", status = report.Status.ToString() },ctx.RequestAborted)
});

static IResult Result(Outcome outcome) => Results.Json(outcome.Body,statusCode: outcome.Status);
foreach (var prefix in new[] { "/api", "/v1" })
{
    var group=app.MapGroup(prefix);
    group.MapGet("/brain/status", (Brain brain, MusicLobe music) => new { family="ANEED/TLex", lobes=brain.Lobes, music=music.Status, queueActions=false });
    group.MapGet("/music/similar/{aneedId:guid}", (Guid aneedId,int? limit,Brain brain,CancellationToken ct) => Result(brain.Infer(new("similar",aneedId,Limit:limit??5),ct)));
    group.MapGet("/music/search", (string q,int? limit,Brain brain,CancellationToken ct) => Result(brain.Infer(new("search",Text:q,Limit:limit??10),ct)));
}
app.MapPost("/api/brain/infer", (InferRequest request,Brain brain,CancellationToken ct) => Result(brain.Infer(request,ct)));
app.MapPost("/api/chat/message", async (ChatRequest request, NativeTLex tlex, CancellationToken ct) =>
{
    if (request.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 1200)
        return Results.BadRequest(new Failure("invalid_request", "Supply a valid session ID and 1–1200 characters."));
    if (!tlex.Ready)
        return Results.Json(new Failure("lobe_unavailable", tlex.Detail), statusCode: 503);
    try
    {
        var (text, tokens) = await tlex.GenerateAsync(request.Message, ct);
        return Results.Ok(new { request.SessionId, speaker = "TLex", reply = text, model = "TLex V8 native", generatedTokens = tokens });
    }
    catch (ArgumentException) { return Results.BadRequest(new Failure("invalid_request", "TLex prompt exceeds model context.")); }
    catch (InvalidDataException) { return Results.Problem("TLex generation failed; check logs.", statusCode: 503); }
});

if (app.Environment.IsDevelopment())
{
    // Explicit human-triggered laboratory endpoint only. No TLex generative fallback.
    app.MapPost("/api/lab/luna", async (LunaExchangeRequest request, LunaLab luna, LabConversationStore store, CancellationToken ct) =>
    {
        try
        {
            var reply = await luna.ReplyAsync(request, ct);
            Guid? exchangeId = request.SaveTranscript ? await store.SaveAsync(request, reply, ct) : null;
            return Results.Ok(new { reply.SessionId, reply.Speaker, reply.Reply, reply.Model, ExchangeId = exchangeId, Saved = exchangeId.HasValue });
        }
        catch (ArgumentException) { return Results.BadRequest(new Failure("invalid_request", "Invalid Luna lab request.")); }
        catch (InvalidOperationException) { return Results.Problem("Luna API key is not configured.", statusCode: 503); }
        catch (OperationCanceledException) { return Results.Problem("Request cancelled or timed out.", statusCode: 504); }
        catch (HttpRequestException) { return Results.Problem("Luna provider request failed.", statusCode: 502); }
        catch (System.Text.Json.JsonException) { return Results.Problem("Luna provider response was invalid.", statusCode: 502); }
        catch (InvalidDataException) { return Results.Problem("Luna provider response was invalid.", statusCode: 502); }
    });
    // One explicit local experiment: real TLex V8 generates, then OpenAI Luna answers.
    // No unattended autonomous loop, no playback, and no implicit transcript saving.
    app.MapPost("/api/lab/duet", async (LunaExchangeRequest request, NativeTLex tlex,
        LunaLab luna, LabConversationStore store, CancellationToken ct) =>
    {
        if (!tlex.Ready)
            return Results.Json(new Failure("lobe_unavailable", tlex.Detail), statusCode: 503);
        if (request.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(request.Message) ||
            request.Message.Length > 1200 || (request.History?.Length ?? 0) > 12)
            return Results.BadRequest(new Failure("invalid_request", "Supply a session ID and message under 1200 characters."));
        try
        {
            var (tlexReply, tokens) = await tlex.GenerateAsync(request.Message, ct);
            var replyRequest = new LunaExchangeRequest(request.SessionId, tlexReply, request.History, request.SaveTranscript);
            var reply = await luna.ReplyAsync(replyRequest, ct);
            var exchangeId = request.SaveTranscript ? await store.SaveAsync(replyRequest, reply, ct) : (Guid?)null;
            return Results.Ok(new { request.SessionId, tlex = tlexReply, tlexTokens = tokens,
                luna = reply.Reply, lunaModel = reply.Model, exchangeId, saved = exchangeId.HasValue });
        }
        catch (ArgumentException) { return Results.BadRequest(new Failure("invalid_request", "Invalid duet request.")); }
        catch (InvalidOperationException) { return Results.Problem("Luna API key is not configured.", statusCode: 503); }
        catch (OperationCanceledException) { return Results.Problem("Request cancelled.", statusCode: 504); }
        catch (HttpRequestException) { return Results.Problem("Luna provider request failed.", statusCode: 502); }
        catch (System.Text.Json.JsonException) { return Results.Problem("Provider response was invalid.", statusCode: 502); }
        catch (InvalidDataException) { return Results.Problem("Model response was invalid.", statusCode: 502); }
    });
    // Starts one finite, opt-in 10-20-message conversation, then returns a run ID immediately.
    // Recorded pairs survive in local JSONL; an API restart ends in-memory runs.
    app.MapPost("/api/lab/duet-runs", (DuetRunRequest request, DuetRuns runs) =>
    {
        if (!runs.TryStart(request, out var status, out var error))
            return Results.BadRequest(new Failure("duet_not_started", error ?? "Unable to start duet."));
        return Results.Accepted($"/api/lab/duet-runs/{status!.RunId}", status);
    });
    app.MapGet("/api/lab/duet-runs/{runId:guid}", (Guid runId, DuetRuns runs) =>
        runs.Get(runId) is { } status ? Results.Ok(status) : Results.NotFound());
    app.MapPost("/api/lab/duet-runs/{runId:guid}/cancel", (Guid runId, DuetRuns runs) =>
        runs.Cancel(runId) ? Results.Accepted() : Results.NotFound());

    app.MapPost("/api/lab/review", async (LabReviewRequest review, LabConversationStore store, CancellationToken ct) =>
    {
        try { await store.AddReviewAsync(review, ct); return Results.Ok(new { saved = true }); }
        catch (ArgumentException) { return Results.BadRequest(new Failure("invalid_review", "Review requires a valid exchangeId and approved/rejected status.")); }
    });
}


app.Run();
