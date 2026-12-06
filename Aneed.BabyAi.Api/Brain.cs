using Microsoft.Extensions.Options;

namespace Aneed.BabyAi.Api;

public sealed record LobeState(string Name, bool Ready, string Detail, int? ReferenceCases=null, int? ReferenceScores=null, double? MaxAbsoluteError=null);
public sealed record InferRequest(string Operation, Guid? AneedId = null, string? Text = null, Guid? SessionId = null, int Limit = 5);
public sealed record ChatRequest(Guid SessionId, string Message);
public sealed record InferResult(string Operation, Guid? SessionId, Guid? AneedId, IReadOnlyList<MusicHit>? Songs, Prediction[]? Predictions);
public sealed record Failure(string Code, string Message);
public sealed record Outcome(int Status, object Body);

public sealed class Brain
{
    private readonly MusicLobe _music;
    private readonly PortableClassifier? _emotion, _intent;
    public IReadOnlyList<LobeState> Lobes { get; }
    public Brain(MusicLobe music, IOptions<BrainOptions> cfg, DenseMath math, NativeTLex language, ILogger<Brain> log)
    {
        _music=music;
        var lobes=new List<LobeState> { new("music",music.Ready,music.Ready ? "Validated CLAP catalog" : "Catalog unavailable") };
        PortableClassifier? Load(string name,string? path)
        {
            if(string.IsNullOrWhiteSpace(path)) { lobes.Add(new(name,false,"Portable export not configured")); return null; }
            try { var m=PortableClassifier.Load(path,name,math); lobes.Add(new(name,true,$"{m.Run}: artifact reference checks passed ({math.Provider})",m.ReferenceCases,m.ReferenceScores,m.MaxAbsoluteError)); return m; }
            catch(Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException or NullReferenceException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
            { log.LogWarning(e,"Cannot load {Lobe} artifact",name); lobes.Add(new(name,false,"Artifact missing, invalid, or failed reference parity")); return null; }
        }
        _emotion=Load("emotion",cfg.Value.EmotionPath); _intent=Load("intent",cfg.Value.IntentPath);
        lobes.AddRange([new("language",language.Ready,language.Detail), new("reasoning/integration",true,"Read-only operation dispatch; no trained reasoning model"), new("personality",false,"No trained personality adapter"), new("memory",false,"Stateless: no listener history retained")]);
        Lobes=lobes.AsReadOnly();
    }
    public Outcome Infer(InferRequest r,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(r.SessionId==Guid.Empty || r.Limit is <1 or >25) return Bad("Invalid sessionId or limit (1–25)");
        bool song=r.AneedId.HasValue && r.AneedId!=Guid.Empty;
        bool text=!string.IsNullOrWhiteSpace(r.Text) && r.Text.Length<=4096;
        Outcome Ok(IReadOnlyList<MusicHit>? songs=null,Prediction[]? predictions=null) => new(200,new InferResult(r.Operation,r.SessionId,r.AneedId,songs,predictions));
        switch(r.Operation)
        {
            case "similar": case "emotion": case "lookup":
                if(!song || r.Text is not null) return Bad("Supply a recording AneedId, not a SAM ID or text");
                if(!_music.Ready) return Missing("music");
                if(_music.Find(r.AneedId!.Value) is not {} hit) return new(404,new Failure("not_found","Unknown AneedId"));
                if(r.Operation=="lookup") return Ok([hit]);
                if(r.Operation=="similar") return Ok(_music.Similar(hit.AneedId,r.Limit,token));
                return _emotion is null ? Missing("emotion") : Ok(predictions:_emotion.Predict(_music.Features(hit.AneedId,_emotion.RequiresNormalizedClap)!,token));
            case "search": case "intent":
                if(!text || r.AneedId.HasValue || (r.Operation=="search" && r.Text!.Length>200)) return Bad("Supply nonempty text (search: 200 characters; intent: 4096)");
                if(r.Operation=="search") return _music.Ready ? Ok(_music.Search(r.Text!,r.Limit,token)) : Missing("music");
                return _intent is null ? Missing("intent") : Ok(predictions:_intent.PredictText(r.Text!,token));
            default: return Bad("Unsupported read-only operation");
        }
    }
    public static Outcome Chat(ChatRequest r) => r.SessionId==Guid.Empty || string.IsNullOrWhiteSpace(r.Message) || r.Message.Length>4096 ? Bad("Supply a sessionId and 1–4096 characters") : Missing("language");
    private static Outcome Bad(string message) => new(400,new Failure("invalid_request",message));
    private static Outcome Missing(string name) => new(503,new Failure("lobe_unavailable",$"{name} lobe unavailable"));
}
