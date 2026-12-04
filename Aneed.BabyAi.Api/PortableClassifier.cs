using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Aneed.BabyAi.Api;

public sealed record Layer(double[][] Weights, double[] Bias, string Activation);
public sealed record Network(Layer[] Layers);
public sealed record Head(string Label, int Network, int Output, double Threshold, string Meaning);
public sealed record Vectorizer(Dictionary<string,int> Vocabulary, double[] Idf, bool Lowercase, int MinN, int MaxN, bool Sublinear, bool Binary, string Norm, string TokenPattern);
public sealed record Example(double[]? Features, string? Text, double[] Probabilities);
public sealed record Export(int Version, string Family, string Lobe, string Run, int Dimension, double[] Mean, double[] Scale, Vectorizer? Tfidf, Network[] Networks, Head[] Heads, Example[] References);
public sealed record Prediction(string Label, string Meaning, double Probability, bool Selected);

public sealed class PortableClassifier
{
    private readonly Export _model;
    private readonly DenseMath _math;
    private readonly FeaturePart[] _parts;
    private readonly int _visibleHeads;
    public bool RequiresNormalizedClap { get; }
    public int ReferenceCases => _model.References.Length;
    public int ReferenceScores => ReferenceCases * _model.Heads.Length;
    public double MaxAbsoluteError { get; }
    public const double Tolerance = 1e-6;
    public string Run => _model.Run;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly Regex Words = new(@"\b[\p{L}\p{Nd}\p{Nl}\p{No}_]{2,}\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static PortableClassifier Load(string path, string lobe, DenseMath math)
    {
        var bytes = File.ReadAllBytes(path);
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.TryGetProperty("format",out _))
        {
            var bundle = ColabBundle.Load(path,lobe,bytes);
            return new(bundle.Model,lobe,math,bundle);
        }
        var model = JsonSerializer.Deserialize<Export>(bytes, Json) ?? throw new InvalidDataException("Empty export");
        return new(model, lobe, math);
    }

    private PortableClassifier(Export m, string lobe, DenseMath math, ColabBundle? bundle=null)
    {
        _model = m; _math = math;
        _visibleHeads=bundle?.VisibleHeads ?? m.Heads.Length;
        _parts=bundle?.Parts ?? (m.Tfidf is {} v0 ? [new("word",0,v0)] : []);
        RequiresNormalizedClap=bundle is not null && lobe=="emotion";
        Require(m.Version == 1 && m.Family is "TLex" or "ANEED" && m.Lobe == lobe && !string.IsNullOrWhiteSpace(m.Run), "Artifact identity");
        Require(m.Dimension > 0 && Finite(m.Mean,m.Dimension) && Finite(m.Scale,m.Dimension) && m.Scale.All(x => x > 0), "Standardization parameters");
        if (lobe == "emotion") Require(m.Dimension == 512 && m.Tfidf is null, "Expected raw 512-D CLAP features");
        else
        {
            Require(_parts.Length>0,"Missing TF-IDF configuration");
            foreach(var part in _parts){ var v=part.Vectorizer;
            Require(lobe == "intent" && v.TokenPattern == @"(?u)\b\w\w+\b" && v.MinN >= 1 && v.MaxN >= v.MinN && v.MaxN <= 5 && v.Norm is "l1" or "l2" or "none", "Unsupported vectorizer");
            Require(v.Vocabulary is not null && v.Vocabulary.Values.Order().SequenceEqual(Enumerable.Range(0,v.Idf.Length)) && Finite(v.Idf,v.Vocabulary.Count) && v.Idf.All(x => x > 0), "Invalid vocabulary or IDF"); }
            Require(_parts.Sum(p=>p.Vectorizer.Idf.Length)==m.Dimension,"Vectorizer input width");
        }
        Require(m.Networks is {Length: > 0} && m.Heads is {Length: > 0}, "Missing trained heads");
        foreach (var net in m.Networks)
        {
            int width = m.Dimension;
            Require(net?.Layers is {Length: > 0}, "Empty network");
            foreach (var layer in net!.Layers)
            {
                Require(layer?.Bias is {Length: > 0} && Finite(layer.Bias,layer.Bias.Length) && layer.Weights?.Length == width && layer.Weights.All(row => Finite(row,layer.Bias.Length)), "Dense layer shape");
                Require(layer!.Activation is "identity" or "relu" or "tanh" or "logistic" or "softmax", "Unsupported activation");
                width = layer.Bias.Length;
            }
            Require(net.Layers[^1].Activation is "logistic" or "softmax", "Expected probability outputs");
        }
        var labels = new HashSet<string>();
        foreach (var h in m.Heads)
            Require(h is not null && !string.IsNullOrWhiteSpace(h.Label) && labels.Add(h.Label) && h.Network >= 0 && h.Network < m.Networks.Length && h.Output >= 0 && h.Output < m.Networks[h.Network].Layers[^1].Bias.Length && h.Threshold is >= 0 and <= 1 && (lobe == "emotion" ? h.Meaning == "songEmotion" : h.Meaning is "listenerState" or "requestedMusic" or "intent" or "actionScore"), "Invalid label mapping");
        Require(m.References is {Length: > 0}, "Reference predictions required");
        foreach (var r in m.References)
        {
            Require(r is not null && Finite(r.Probabilities,m.Heads.Length), "Reference shape");
            var features=lobe=="intent" ? Vectorize(r!.Text ?? throw new InvalidDataException("Reference text required"),default) : r!.Features ?? [];
            var actual = Evaluate(features,default);
            MaxAbsoluteError=Math.Max(MaxAbsoluteError,actual.Select((p,i)=>Math.Abs(p.Probability-r.Probabilities[i])).Max());
        }
        Require(MaxAbsoluteError<=Tolerance,$"Reference parity failed: {ReferenceScores} scores, max absolute error {MaxAbsoluteError:R}, tolerance {Tolerance:R}");
    }

    public Prediction[] PredictText(string text, CancellationToken token = default)
        => Predict(Vectorize(text,token),token);

    private double[] Vectorize(string text,CancellationToken token)
    {
        var result=new double[_model.Dimension];
        foreach(var part in _parts){ var v=part.Vectorizer;
        var input=v.Lowercase ? text.ToLowerInvariant() : text;
        var x = new double[v.Idf.Length];
        if(part.Analyzer=="char_wb")
        {
            foreach(var word in input.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
            {
                var padded=" "+word+" ";
                for(int n=v.MinN;n<=v.MaxN;n++){
                    token.ThrowIfCancellationRequested();
                    int length=Math.Min(n,padded.Length);
                    for(int i=0;i+length<=padded.Length;i++) if(v.Vocabulary.TryGetValue(padded.Substring(i,length),out var col)) x[col]++;
                    if(n>=padded.Length) break;
                }
            }
        } else {
        var words = Words.Matches(input).Select(m => m.Value).ToArray();
        for (int n=v.MinN;n<=v.MaxN;n++) for (int i=0;i+n<=words.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            if (v.Vocabulary.TryGetValue(string.Join(' ',words,i,n),out var col)) x[col]++;
        }
        }
        for(int i=0;i<x.Length;i++) if(x[i]>0) x[i]=(v.Binary ? 1 : v.Sublinear ? 1+Math.Log(x[i]) : x[i])*v.Idf[i];
        var norm = v.Norm switch { "l1" => x.Sum(), "l2" => Math.Sqrt(x.Sum(z => z*z)), _ => 1 };
        if (norm>0) for(int i=0;i<x.Length;i++) x[i]/=norm;
        x.CopyTo(result,part.Offset);
        }
        return result;
    }

    public Prediction[] Predict(double[] features, CancellationToken token = default)
        => Evaluate(features,token)[.._visibleHeads];

    private Prediction[] Evaluate(double[] features,CancellationToken token)
    {
        Require(Finite(features,_model.Dimension),"Input dimension or value");
        var normalized = features.Select((x,i) => (x-_model.Mean[i])/_model.Scale[i]).ToArray();
        var outputs = _model.Networks.Select(net => {
            var x = normalized;
            foreach(var layer in net.Layers)
            {
                token.ThrowIfCancellationRequested();
                var y = _math.Affine(x,layer,token);
                if (y.Any(z => !double.IsFinite(z))) throw new InvalidDataException("Nonfinite layer result");
                if(layer.Activation == "softmax") { double max=y.Max(); for(int i=0;i<y.Length;i++) y[i]=Math.Exp(y[i]-max); double sum=y.Sum(); for(int i=0;i<y.Length;i++) y[i]/=sum; }
                else for(int i=0;i<y.Length;i++) y[i]=layer.Activation switch { "logistic" => 1/(1+Math.Exp(-y[i])), "relu" => Math.Max(0,y[i]), "tanh" => Math.Tanh(y[i]), _ => y[i] };
                x=y;
            }
            return x;
        }).ToArray();
        return _model.Heads.Select(h => { var p=outputs[h.Network][h.Output]; return new Prediction(h.Label,h.Meaning,p,p>=h.Threshold); }).ToArray();
    }
    private static bool Finite(double[]? x,int n) => x?.Length==n && x.All(double.IsFinite);
    private static void Require(bool ok,string reason) { if(!ok) throw new InvalidDataException(reason); }
}
