using System.Security.Cryptography;
using System.Text.Json;

namespace Aneed.BabyAi.Api;

internal sealed record FeaturePart(string Analyzer, int Offset, Vectorizer Vectorizer);
internal sealed record ColabBundle(Export Model, FeaturePart[] Parts, int VisibleHeads)
{
    static JsonElement P(JsonElement e,string k) => e.GetProperty(k);
    static string S(JsonElement e,string k) => P(e,k).GetString() ?? throw new InvalidDataException(k);
    static T Read<T>(JsonElement e) => e.Deserialize<T>() ?? throw new InvalidDataException(typeof(T).Name);
    static void Check(bool ok,string detail) { if(!ok) throw new InvalidDataException(detail); }

    public static ColabBundle Load(string path,string lobe,byte[] native)
    {
        var dir=Path.GetDirectoryName(Path.GetFullPath(path))!;
        using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,"export.manifest.json")));
        var meta=manifest.RootElement;
        Check(S(meta,"family")=="ANEED/TLex" && P(meta,"format_version").GetInt32()==1,"Wrong Colab manifest");
        void Verify(string name, byte[] bytes)
        {
            var file=P(P(meta,"files"),name);
            Check(bytes.LongLength==P(file,"bytes").GetInt64() && Convert.ToHexString(SHA256.HashData(bytes)).Equals(S(file,"sha256"),StringComparison.OrdinalIgnoreCase),"Manifest mismatch: "+name);
        }
        Verify(lobe+".native.json",native);
        var refName=lobe+".reference.json"; var refBytes=File.ReadAllBytes(Path.Combine(dir,refName)); Verify(refName,refBytes);
        using var model=JsonDocument.Parse(native); using var refs=JsonDocument.Parse(refBytes);
        var m=model.RootElement;
        Check(S(m,"format")=="aneed-native-model" && P(m,"format_version").GetInt32()==1 && S(m,"lobe")== (lobe=="emotion"?"music_emotion":"intent_emotion"),"Wrong native export");
        var source=lobe=="emotion"?"runs/tlex-music-09/emotion_models.joblib":"runs/tlex-intent-emotion-02/tlex-heads.joblib";
        Check(Read<string[]>(P(meta,"sources")).Contains(source),"Wrong training source");
        var nets=new List<Network>(); var heads=new List<Head>(); var referencePaths=new List<string[]>(); var parts=new List<FeaturePart>();
        int width,visible;
        int Logistic(JsonElement obj,bool binary)
        {
            Check(S(obj,"type")=="logistic_regression" && P(obj,"n_features").GetInt32()==width,"Expected logistic estimator");
            var rows=Read<double[][]>(P(obj,"coefficients")); var bias=Read<double[]>(P(obj,"intercepts"));
            Check(rows.Length==bias.Length && rows.All(r=>r.Length==width),"Invalid sklearn coefficient orientation");
            Check(binary ? rows.Length==1 && Read<int[]>(P(obj,"classes")).SequenceEqual(new[]{0,1}) && P(obj,"binary_probability_column").GetInt32()==1 : S(obj,"multiclass_probability")=="softmax", "Unsupported probability transform");
            var transposed=Enumerable.Range(0,width).Select(i=>rows.Select(row=>row[i]).ToArray()).ToArray();
            nets.Add(new([new(transposed,bias,binary?"logistic":"softmax")])); return nets.Count-1;
        }
        void Head(string label,int net,int output,double threshold,string meaning,params string[] keys){heads.Add(new(label,net,output,threshold,meaning));referencePaths.Add(keys);}
        if(lobe=="emotion")
        {
            var input=P(m,"input"); width=P(input,"dimension").GetInt32();
            Check(width==512 && S(input,"type")=="clap_normalized_embedding" && S(input,"model_id")=="laion/clap-htsat-unfused","Expected normalized catalog CLAP");
            var labels=Read<string[]>(P(m,"labels"));var shared=P(m,"shared");
            Check(S(shared,"type")=="mlp_classifier" && P(shared,"n_features").GetInt32()==width && P(shared,"n_outputs").GetInt32()==labels.Length && Read<int[]>(P(shared,"classes")).SequenceEqual(Enumerable.Range(0,labels.Length)),"Shared MLP columns");
            var weights=Read<double[][][]>(P(shared,"coefficients"));var biases=Read<double[][]>(P(shared,"intercepts"));Check(weights.Length==biases.Length,"MLP shape");
            nets.Add(new(weights.Select((w,i)=>new Layer(w,biases[i],S(shared,i==weights.Length-1?"output_activation":"activation"))).ToArray()));
            for(int i=0;i<labels.Length;i++) {var label=labels[i];var selection=S(P(m,"selected"),label);Check(selection is "linear" or "shared","Unsupported selection"); bool linear=selection=="linear"; Head(label,linear?Logistic(P(P(m,"linear"),label),true):0,linear?0:i,.5,"songEmotion","selected_probabilities",label);}
            visible=heads.Count;
            for(int i=0;i<labels.Length;i++) Head("shared:"+labels[i],0,i,.5,"songEmotion","shared_probabilities",labels[i]);
        }
        else
        {
            var union=P(m,"vectorizer");width=P(union,"feature_count").GetInt32(); Check(S(union,"type")=="feature_union" && S(union,"feature_order")=="concatenate_in_transformer_list_order","Unsupported vectorizer order");
            int offset=0;
            foreach(var p in P(union,"parts").EnumerateArray())
            {
                var analyzer=S(p,"analyzer");Check(S(p,"type")=="tfidf" && analyzer is "word" or "char_wb" && P(p,"strip_accents").ValueKind==JsonValueKind.Null && P(p,"stop_words").ValueKind==JsonValueKind.Null && P(p,"use_idf").GetBoolean() && P(p,"offset").GetInt32()==offset,"Unsupported TF-IDF part");
                var range=Read<int[]>(P(p,"ngram_range"));Check(range.Length==2,"ngram_range");
                var v=new Vectorizer(Read<Dictionary<string,int>>(P(p,"vocabulary")),Read<double[]>(P(p,"idf")),P(p,"lowercase").GetBoolean(),range[0],range[1],P(p,"sublinear_tf").GetBoolean(),P(p,"binary").GetBoolean(),S(p,"norm"),S(p,"token_pattern"));
                parts.Add(new(analyzer,offset,v)); offset+=v.Idf.Length;
            }
            Check(offset==width && parts.Count>0,"Feature union dimension");
            foreach(var group in new[]{"intents","actions"})
            {
                var h=P(P(m,"heads"),group);var labels=Read<string[]>(P(m,group));var thresholds=Read<double[]>(P(P(m,"thresholds"),group));var est=P(h,"estimators");
                Check(S(h,"type")=="one_vs_rest" && est.GetArrayLength()==labels.Length && thresholds.Length==labels.Length && Read<int[]>(P(h,"classes")).SequenceEqual(Enumerable.Range(0,labels.Length)),"OvR class order");
                for(int i=0;i<labels.Length;i++) Head(labels[i],Logistic(est[i],true),0,thresholds[i],group=="actions"?"actionScore":"intent","probabilities",group,labels[i]);
            }
            var emotion=P(P(m,"heads"),"emotion");var classes=Read<string[]>(P(emotion,"classes")); int net=Logistic(emotion,false);Check(classes.Length==nets[net].Layers[0].Bias.Length,"Sentiment classes");
            for(int i=0;i<classes.Length;i++)Head(classes[i],net,i,P(m,"emotion_confidence_threshold").GetDouble(),"listenerState","probabilities","emotion",classes[i]);
            visible=heads.Count;
        }
        var examples=refs.RootElement.EnumerateArray().Select(r=>new Example(lobe=="emotion"?Read<double[]>(P(r,"embedding")):null,lobe=="intent"?S(r,"text"):null,referencePaths.Select(keys=>keys.Aggregate(r,P).GetDouble()).ToArray())).ToArray();
        return new(new(1,"TLex",lobe,source,width,new double[width],Enumerable.Repeat(1d,width).ToArray(),null,nets.ToArray(),heads.ToArray(),examples),parts.ToArray(),visible);
    }
}
