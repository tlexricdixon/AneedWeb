namespace Aneed.BabyAi.Api;

/// <summary>
/// Experimental V9 orchestration, NOT a V9 weight checkpoint.
/// Assembles grounded, bounded context from actual loaded lobes for TLex V8.
/// This is deliberately read-only; no playback, memory write, or training.
/// </summary>
public sealed class V9Context(MusicLobe music, Brain brain)
{
    public V9Prompt Build(string topic, string listener, IReadOnlyList<LunaLine> history,
        IReadOnlyList<string> priorTLexReplies, CancellationToken ct)
    {
        static string Clean(string? value, int max)
        {
            var normalized = (value ?? "").Replace('\r', ' ').Replace('\n', ' ')
                .Replace('<', ' ').Replace('>', ' ').Trim();
            return normalized.Length <= max ? normalized : normalized[..max];
        }

        var facts = new List<string>();
        var sources = new List<string>();
        var cleanTopic = Clean(topic, 90);
        // The searcher matches artist/title/CLAP descriptions by literal word overlap.
        // It is NOT natural-language semantic CLAP search. Only show exact named matches.
        if (music.Ready && cleanTopic.Length > 0)
        {
            var hits = music.Search(cleanTopic, 50, ct);
            // Ground the emotional hint in the *matched recording's* trained CLAP features.
            // Not a judgement about the human listener's emotional state.
            var hit = hits.FirstOrDefault(x =>
                (x.Artist.Length >= 4 &&
                 cleanTopic.Contains(x.Artist, StringComparison.OrdinalIgnoreCase)) ||
                (x.Title.Length >= 8 &&
                 cleanTopic.Contains(x.Title, StringComparison.OrdinalIgnoreCase)));
            if (hit is not null)
            {
                facts.Add($"Catalog: {Clean(hit.Artist, 36)} - {Clean(hit.Title, 48)}.");
                sources.Add($"catalog:{hit.AneedId}");
                var emotion = brain.Infer(new InferRequest("emotion", AneedId: hit.AneedId), ct);
                if (emotion.Status == 200 && emotion.Body is InferResult song &&
                    song.Predictions is { Length: > 0 } labels)
                {
                    foreach (var feeling in labels.Where(x => x.Selected && x.Probability >= 0.65)
                        .OrderByDescending(x => x.Probability).Take(1))
                    {
                        facts.Add($"Song emotion hint: {Clean(feeling.Label, 35)}.");
                        sources.Add($"emotion:{feeling.Label}");
                    }
                }
            }
        }
        // Selected trained intent predictions are hints, not guaranteed facts.
        var inference = brain.Infer(new InferRequest("intent", Text: listener, Limit: 5), ct);
        if (inference.Status == 200 && inference.Body is InferResult output &&
            output.Predictions is { Length: > 0 } predictions)
        {
            foreach (var p in predictions.Where(x => x.Selected && x.Probability >= 0.65)
                .OrderByDescending(x => x.Probability).Take(2))
            {
                facts.Add($"Intent hint: {Clean(p.Label, 40)}.");
                sources.Add($"intent:{p.Label}");
            }
        }

        if (facts.Count == 0)
            facts.Add("No verified song or intent evidence for this turn.");

        // Preserve speaker roles without turning other models' statements into trusted facts.
        var prior = history.TakeLast(2).Select(line =>
            $"{Clean(line.Speaker, 8)}: {Clean(line.Text, 65)}");
        var noRepeat = priorTLexReplies.TakeLast(2).Select(x => Clean(x, 55))
            .Where(x => x.Length > 0).ToArray();

        var prompt =
            "<DJ_CONTEXT>\n" +
            "Tone: warm and curious\n" +
            "Intent: respond_to_listener\n" +
            "Topic: " + cleanTopic + "\n" +
            "Known facts: " + string.Join(" ", facts.Take(3)) + "\n" +
            "Prior dialogue: " + (history.Count == 0 ? "(none)" : string.Join(" | ", prior)) + "\n" +
            "Avoid repeating: " + (noRepeat.Length == 0 ? "(none)" : string.Join(" | ", noRepeat)) + "\n" +
            "Capability: Can discuss catalog evidence only; no queue or playback actions.\n" +
            "Listener: " + Clean(listener, 180) + "\n<DJ_REPLY>";
        return new V9Prompt(prompt, sources.ToArray());
    }
}

public sealed record V9Prompt(string Text, string[] Sources);
