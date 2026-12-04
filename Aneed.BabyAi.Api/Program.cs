using Aneed.BabyAi.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088");
builder.Services.Configure<BrainOptions>(builder.Configuration.GetSection("BabyAi"));
builder.Services.AddSingleton<MusicLobe>();
var app = builder.Build();

// Intentionally loopback-only. Never expose model endpoints on the public interface by default.
var listen = app.Configuration["BabyAi:ListenUrl"] ?? "http://127.0.0.1:5088";
if (!Uri.TryCreate(listen, UriKind.Absolute, out var binding) ||
    binding.Scheme != Uri.UriSchemeHttp ||
    binding.Host is not ("localhost" or "127.0.0.1" or "[::1]" or "::1"))
    throw new InvalidOperationException("BabyAi:ListenUrl must be a loopback HTTP address.");

app.MapGet("/health", (MusicLobe music) =>
    Results.Ok(new { service = "ANEED Baby AI", runtime = ".NET 10", music = music.Status }));

app.MapGet("/v1/brain/status", (MusicLobe music) => Results.Ok(new
{
    identity = "ANEED / TLex / Baby AI",
    localRuntime = "dotnet",
    pythonService = false,
    music = music.Status,
    emotion = "not-loaded: trained joblib requires an approved portable export",
    intent = "not-loaded: trained joblib requires an approved portable export",
    language = "not-loaded: no TLex generative checkpoint verified",
    chat = "disabled until actual local model inference exists",
    queueActions = "disabled"
}));

app.MapGet("/v1/music/similar/{aneedId:guid}", (Guid aneedId, int? limit, MusicLobe music) =>
{
    if (!music.Ready) return Results.Problem("Music catalog unavailable.", statusCode: 503);
    var hits = music.Similar(aneedId, Math.Clamp(limit ?? 5, 1, 25));
    return hits is null ? Results.NotFound() : Results.Ok(new { aneedId, recommendations = hits });
});

app.MapGet("/v1/music/search", (string q, int? limit, MusicLobe music) =>
{
    if (!music.Ready) return Results.Problem("Music catalog unavailable.", statusCode: 503);
    if (string.IsNullOrWhiteSpace(q) || q.Length > 200) return Results.BadRequest("q must contain 1–200 characters.");
    return Results.Ok(new { query = q, matches = music.Search(q, Math.Clamp(limit ?? 10, 1, 25)) });
});

app.Run();
