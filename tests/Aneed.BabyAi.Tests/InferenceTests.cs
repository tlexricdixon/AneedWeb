using Aneed.BabyAi.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aneed.BabyAi.Tests;

public sealed class InferenceTests : IDisposable
{
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    static readonly Guid Seed=new("00000000-0000-0000-0000-000000000001"), B=new("00000000-0000-0000-0000-000000000002"), C=new("00000000-0000-0000-0000-000000000003");
    readonly BrainOptions cfg=new();
    readonly DenseMath math=new(Options.Create(new BrainOptions()),NullLogger<DenseMath>.Instance);
    string Save(string name,string text){var p=Path.Combine(dir,name);File.WriteAllText(p,text);return p;}
    static double[] Vector(params double[] values)=>values.Concat(new double[512-values.Length]).ToArray();
    static string Row(Guid id,double[] vector,string title="Recording",string model="laion/clap-htsat-unfused")=>JsonSerializer.Serialize(new{aneed_id=id,artist="Artist",title,album="Collection",model_id=model,analysis_version="clap-htsat-unfused-3clips-v1",embedding=vector});
    MusicLobe Catalog(params string[] rows){cfg.CatalogPath=Save("catalog",string.Join('\n',rows));cfg.ManifestPath=Save("manifest",JsonSerializer.Serialize(new{sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(cfg.CatalogPath)))}));return Music();}
    MusicLobe Music()=>new(Options.Create(cfg),NullLogger<MusicLobe>.Instance);
    Brain Coordinator()=>new(Music(),Options.Create(cfg),math,new NativeTLex(Options.Create(cfg),NullLogger<NativeTLex>.Instance),NullLogger<Brain>.Instance);
    [Fact] public void CatalogRejectsBadRecordsAndRanksCosineDeterministically(){var m=Catalog("{broken", "null",Row(Guid.Empty,Vector(1)),Row(Seed,[1]),Row(Seed,Vector(0)),Row(Seed,Vector(1),""),Row(Seed,Vector(1),model:"wrong"),Row(Seed,Vector(1)),Row(C,Vector(3,4)),Row(B,Vector(3,4)),Row(B,Vector(1))); Assert.True(m.Ready); Assert.Equal(new[]{B,C},m.Similar(Seed,10)!.Select(h=>h.AneedId));Assert.Equal(.6,m.Similar(Seed,1)![0].Score,6);Assert.Equal(3,m.Search("Collection",5).Count); Assert.Null(m.Find(Guid.NewGuid()));Assert.Equal(Seed,m.Find(Seed)!.AneedId);}
    [Fact] public void ManifestAndCatalogOrderAreEnforced(){Catalog(Row(Seed,Vector(1)));cfg.CatalogIdsPath=Save("ids",JsonSerializer.Serialize(new[]{B}));Assert.False(Music().Ready);cfg.CatalogIdsPath=null;File.AppendAllText(cfg.CatalogPath!," ");Assert.False(Music().Ready);}
    Export Emotion(){var weights=Enumerable.Range(0,512).Select(i=>new[]{i==0?2d:0,i==1?1d:0}).ToArray();return new(1,"TLex","emotion","fixture",512,Vector(1),Enumerable.Repeat(1d,512).ToArray(),null,[new([new(weights,[0,0],"relu"),new([[1,-1],[1,1]],[0,0],"logistic")])],[new("warm",0,0,.7,"songEmotion"),new("cool",0,1,.5,"songEmotion")],[new(Vector(2,-1),null,[.8807970779778823,.11920292202211755])]);}
    Export Intent()=>new(1,"ANEED","intent","fixture",2,[0,0],[1,1],new(new(){{"quiet",0},{"quiet music",1}},[1,2],true,1,2,false,false,"l2",@"(?u)\b\w\w+\b"),[new([new([[1], [2]],[0],"logistic")]),new([new([[0],[0]],[0],"logistic")])],[new("calmer",0,0,.9,"requestedMusic"),new("tired",1,0,.7,"listenerState")],[new(null,"Quiet music",[1/(1+Math.Exp(-Math.Sqrt(5))),.5])]);
    string Artifact(Export e)=>Save(e.Lobe+".json",JsonSerializer.Serialize(e));
    [Fact] public void CpuEmotionMlpMatchesGolden(){Assert.Equal("cpu",math.Provider);var m=PortableClassifier.Load(Artifact(Emotion()),"emotion",math);var p=m.Predict(Vector(2,-1));Assert.True(p[0].Selected);Assert.False(p[1].Selected);Assert.Equal(.8807970779778823,p[0].Probability,10);}
    [Fact] public void IntentUsesExportedVocabularyAndSeparateHeads(){var m=PortableClassifier.Load(Artifact(Intent()),"intent",math);var p=m.PredictText("QUIET music");Assert.True(p[0].Selected);Assert.False(p[1].Selected);Assert.Equal("requestedMusic",p[0].Meaning);Assert.Equal("listenerState",p[1].Meaning);Assert.Equal(.5,m.PredictText("unknown")[0].Probability);}
    [Fact] public void RejectsWrongReferencesAndOtherFamilies(){var m=Intent();Assert.Throws<InvalidDataException>(()=>PortableClassifier.Load(Artifact(m with{References=[new(null,"quiet",[0,0])]}),"intent",math));Assert.Throws<InvalidDataException>(()=>PortableClassifier.Load(Artifact(m with{Family="AGNI"}),"intent",math));}
    [Fact] public void MissingArtifactsDoNotInventResponses(){cfg.EmotionPath=Path.Combine(dir,"missing");var b=Coordinator();Assert.False(b.Lobes.Single(l=>l.Name=="emotion").Ready);Assert.Equal(503,b.Infer(new("intent",Text:"request"),default).Status);Assert.Equal(503,Brain.Chat(new(Guid.NewGuid(),"hello")).Status);}
    [Fact] public void SessionsAreStatelessAndMutationsRejected(){cfg.IntentPath=Artifact(Intent());var b=Coordinator();var s1=Guid.NewGuid();var s2=Guid.NewGuid();InferResult Ask(Guid s,string t)=>Assert.IsType<InferResult>(b.Infer(new("intent",Text:t,SessionId:s),default).Body);Assert.True(Ask(s1,"quiet music").Predictions![0].Selected);var second=Ask(s2,"unrelated");Assert.Equal(s2,second.SessionId);Assert.False(second.Predictions![0].Selected);Assert.Equal(400,b.Infer(new("enqueue",Seed),default).Status);Assert.Equal(400,b.Infer(new("play",Seed),default).Status);Assert.False(b.Lobes.Single(l=>l.Name=="memory").Ready);}
    public void Dispose(){math.Dispose();Directory.Delete(dir,true);}
}
