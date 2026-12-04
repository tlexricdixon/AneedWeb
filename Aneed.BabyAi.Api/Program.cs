using Aneed.BabyAi.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088");
builder.Services.Configure<BrainOptions>(builder.Configuration.GetSection("BabyAi"));
builder.Services.AddSingleton<MusicLobe>();
builder.Services.AddSingleton<DenseMath>();
builder.Services.AddSingleton<Brain>();
builder.Services.AddHealthChecks();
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

app.Run();
