using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizers.DotNet;

namespace Aneed.BabyAi.Api;

/// <summary>
/// Actual TLex V8 neural token generation: private ONNX + original Hugging Face tokenizer.
/// Does not call a hosted model. Never substitutes Luna when TLex weights are unavailable.
/// </summary>
public sealed class NativeTLex : IDisposable
{
    private readonly InferenceSession? _session;
    private readonly Tokenizer? _tokenizer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _ctx = 512, _user, _assistant, _eos, _pad;
    private readonly int _vocab;
    public bool Ready => _session is not null && _tokenizer is not null;
    public string Detail { get; }

    public NativeTLex(IOptions<BrainOptions> options, ILogger<NativeTLex> log)
    {
        var dir = options.Value.LanguageBundlePath;
        if (string.IsNullOrWhiteSpace(dir))
        {
            Detail = "TLex V8 native bundle not configured (BabyAi:LanguageBundlePath)";
            return;
        }
        InferenceSession? candidateSession = null;
        Tokenizer? candidateTokenizer = null;
        try
        {
            string modelPath = Path.Combine(dir, "model.onnx");
            string tokenizerPath = Path.Combine(dir, "tokenizer.json");
            string manifestPath = Path.Combine(dir, "manifest.json");
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            CheckSha(modelPath, root.GetProperty("modelSha256").GetString()!);
            CheckSha(tokenizerPath, root.GetProperty("tokenizerSha256").GetString()!);
            if (root.GetProperty("name").GetString() != "ANEED TLex V8")
                throw new InvalidDataException("Bundle must identify TLex V8.");
            _ctx = root.GetProperty("ctx").GetInt32();
            _vocab = root.GetProperty("vocab").GetInt32();
            if (_ctx != 512 || _vocab < 100)
                throw new InvalidDataException("Unexpected native architecture.");
            var special = root.GetProperty("special");
            _user = special.GetProperty("user").GetInt32();
            _assistant = special.GetProperty("assistant").GetInt32();
            _eos = special.GetProperty("eos").GetInt32();
            _pad = special.GetProperty("pad").GetInt32();
            candidateTokenizer = new Tokenizer(vocabPath: tokenizerPath);
            // Ensure the exact tokenizer implementation produces the original Colab IDs.
            foreach (var item in root.GetProperty("goldenTokenization").EnumerateArray())
            {
                var actual = candidateTokenizer.Encode(item.GetProperty("text").GetString()!)
                    .Select(id => checked((int)id)).ToArray();
                var expected = item.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                if (!actual.SequenceEqual(expected))
                    throw new InvalidDataException("Hugging Face tokenizer mismatch; refusing V8 inference.");
            }
            candidateSession = new InferenceSession(modelPath);
            if (!candidateSession.InputMetadata.ContainsKey("input_ids") ||
                !candidateSession.OutputMetadata.ContainsKey("next_logits"))
                throw new InvalidDataException("Unexpected ONNX input/output names.");
            _tokenizer = candidateTokenizer;
            _session = candidateSession;
            Detail = "TLex V8 ONNX weights and tokenizer hash/parity verified";
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or
                                   UnauthorizedAccessException or ArgumentException or
                                   OnnxRuntimeException or InvalidOperationException or OverflowException)
        {
            candidateSession?.Dispose();
            candidateTokenizer?.Dispose();
            log.LogWarning(ex, "Native TLex V8 unavailable");
            Detail = "TLex V8 export missing or did not pass verification (see server logs)";
        }
    }

    private static void CheckSha(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Model or tokenizer SHA256 mismatch.");
    }

    public async Task<(string Reply, int GeneratedTokens)> GenerateAsync(
        string listener, CancellationToken ct, IReadOnlyList<LunaLine>? recent = null)
    {
        if (!Ready) throw new InvalidOperationException(Detail);
        if (string.IsNullOrWhiteSpace(listener) || listener.Length > 1200)
            throw new ArgumentException("Listener message must contain 1–1200 characters.");
        // V8 was trained with a DJ_CONTEXT prompt, not a generic roleplay chat transcript.
        // A caller may supply a preformatted context or use this conservative social fallback.
        var history = recent is { Count: > 0 }
            ? string.Join(" | ", recent.TakeLast(4).Select(line =>
                line.Speaker + ": " +
                line.Text.Replace("\r", " ").Replace("\n", " ")[..Math.Min(line.Text.Length, 110)]))
            : "(none)";
        var prompt = listener.StartsWith("<DJ_CONTEXT>", StringComparison.Ordinal)
            ? listener
            : "<DJ_CONTEXT>\nTone: warm\nIntent: social_reply\nKnown facts: No music lookup was requested.\n" +
              "Prior dialogue: " + history + "\nCapability: Read-only; no queue or playback actions have occurred.\n" +
              "Listener: " + listener.Replace("\r", " ").Replace("\n", " ") + "\n<DJ_REPLY>";

        await _gate.WaitAsync(ct);
        try
        {
            var tokens = new List<int> { _user };
            tokens.AddRange(_tokenizer!.Encode(prompt).Select(id => checked((int)id)));
            tokens.Add(_eos);
            tokens.Add(_assistant);
            const int budget = 72;
            if (tokens.Count + budget > _ctx)
                throw new ArgumentException("The prompt exceeds TLex's 512-token context budget.");

            var generated = new List<int>();
            for (int step = 0; step < budget; step++)
            {
                ct.ThrowIfCancellationRequested();
                var input = new DenseTensor<long>(tokens.Select(x => (long)x).ToArray(),
                    [1, tokens.Count]);
                using var outputs = _session!.Run([
                    NamedOnnxValue.CreateFromTensor("input_ids", input)
                ]);
                var logits = outputs.First(x => x.Name == "next_logits").AsTensor<float>().ToArray();
                if (logits.Length != _vocab)
                    throw new InvalidDataException("ONNX returned incompatible vocabulary logits.");
                int winner = 0;
                for (int j = 1; j < logits.Length; j++)
                    if (logits[j] > logits[winner]) winner = j;
                if (winner == _eos || winner == _pad || winner == _user || winner == _assistant)
                    break;
                generated.Add(winner);
                tokens.Add(winner);
            }
            // Rust HF tokenizer handles the same BPE decoder as Colab.
            var text = _tokenizer.Decode(generated.Select(x => (uint)x).ToArray()).Trim();
            if (text.Length == 0)
                throw new InvalidDataException("V8 generated no text.");
            return (text[..Math.Min(text.Length, 1200)], generated.Count);
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        _session?.Dispose();
        _tokenizer?.Dispose();
        _gate.Dispose();
    }
}
