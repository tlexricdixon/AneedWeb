using Aneed.BabyAi.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088");
builder.Services.Configure<BrainOptions>(builder.Configuration.GetSection("BabyAi"));
builder.Services.AddSingleton<MusicLobe>();
builder.Services.AddSingleton<DenseMath>();
builder.Services.AddSingleton<Brain>();
builder.Services.AddHealthChecks();
builder.Services.AddHttpClient("OpenAI-Luna", client => client.Timeout = TimeSpan.FromSeconds(45));
builder.Services.AddSingleton<LunaLab>();
builder.Services.AddSingleton<LabConversationStore>();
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
app.MapPost("/api/chat/message", (ChatRequest request) => Result(Brain.Chat(request)));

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
    app.MapPost("/api/lab/review", async (LabReviewRequest review, LabConversationStore store, CancellationToken ct) =>
    {
        try { await store.AddReviewAsync(review, ct); return Results.Ok(new { saved = true }); }
        catch (ArgumentException) { return Results.BadRequest(new Failure("invalid_review", "Review requires a valid exchangeId and approved/rejected status.")); }
    });
}


app.Run();
