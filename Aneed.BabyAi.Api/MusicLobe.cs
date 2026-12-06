using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Aneed.BabyAi.Api;

public sealed record MusicHit(Guid AneedId, string Artist, string Title, string? Album,
    double Score, string Method);

public sealed class MusicLobe
{
    private const int Dimension = 512;
    private const string ModelId = "laion/clap-htsat-unfused";
    private const string AnalysisVersion = "clap-htsat-unfused-3clips-v1";
    private readonly Song[] _songs;
    private readonly Dictionary<Guid, int> _byId;
    public bool Ready { get; }
    public object Status { get; }

    private sealed record Song(Guid Id, string Artist, string Title, string? Album,
        string Descriptors, float[] Vector, float[] Raw);

    public MusicLobe(IOptions<BrainOptions> options, ILogger<MusicLobe> logger)
    {
        var cfg = options.Value;
        _songs = [];
        _byId = new Dictionary<Guid, int>();
        if (string.IsNullOrWhiteSpace(cfg.CatalogPath) ||
            string.IsNullOrWhiteSpace(cfg.ManifestPath))
        {
            Status = new { state = "not_configured", count = 0, reason = "Set BabyAi:CatalogPath and BabyAi:ManifestPath" };
            return;
        }
        try
        {
            var catalogFile = Path.GetFullPath(cfg.CatalogPath);
            var manifestFile = Path.GetFullPath(cfg.ManifestPath);
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestFile));
            var sha = manifest.RootElement.GetProperty("sha256").GetString();
            using var stream = File.OpenRead(catalogFile);
            {
                var actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(sha, actual, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Catalog SHA256 does not match original Colab manifest.");
            }

            var accepted = new List<Song>();
            var seen = new HashSet<Guid>();
            var rejected = 0;
            stream.Position = 0;
            using var lines = new StreamReader(stream);
            while (lines.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.GetProperty("model_id").GetString() != ModelId ||
                        root.GetProperty("analysis_version").GetString() != AnalysisVersion)
                        throw new InvalidDataException("Unexpected CLAP model/version");
                    if (!Guid.TryParse(root.GetProperty("aneed_id").GetString(), out var id) ||
                        id == Guid.Empty || seen.Contains(id)) throw new InvalidDataException("Missing or duplicate ANEED ID");
                    var artist = root.GetProperty("artist").GetString();
                    var title = root.GetProperty("title").GetString();
                    if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title))
                        throw new InvalidDataException("Missing artist/title");

                    var embedding = root.GetProperty("embedding");
                    if (embedding.ValueKind == JsonValueKind.String)
                    {
                        using var parsed = JsonDocument.Parse(embedding.GetString()!);
                        embedding = parsed.RootElement.Clone();
                    }
                    if (embedding.ValueKind != JsonValueKind.Array ||
                        embedding.GetArrayLength() != Dimension)
                        throw new InvalidDataException("Embedding must contain 512 elements");
                    var vector = new float[Dimension];
                    double sq = 0;
                    var pos = 0;
                    foreach (var item in embedding.EnumerateArray())
                    {
                        var value = item.GetSingle();
                        if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite vector");
                        vector[pos++] = value;
                        sq += (double)value * value;
                    }
                    if (sq <= 0) throw new InvalidDataException("Zero vector");
                    var raw = (float[])vector.Clone();
                    var norm = Math.Sqrt(sq);
                    for (var i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);

                    var album = root.TryGetProperty("album", out var albumEl) && albumEl.ValueKind == JsonValueKind.String
                        ? albumEl.GetString() : null;
                    var descriptions = root.TryGetProperty("top_descriptions", out var desc)
                        ? desc.ToString() : "";
                    accepted.Add(new Song(id, artist!, title!, album, descriptions, vector, raw));
                    seen.Add(id);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or KeyNotFoundException or FormatException or InvalidOperationException)
                {
                    rejected++;
                }
            }

            if (accepted.Count == 0) throw new InvalidDataException("No valid ANEED catalog recordings");
            // Validate original V9 catalog order when the optional manifest is supplied.
            if (!string.IsNullOrWhiteSpace(cfg.CatalogIdsPath))
            {
                using var ids = JsonDocument.Parse(File.ReadAllText(cfg.CatalogIdsPath));
                if (ids.RootElement.GetArrayLength() != accepted.Count)
                    throw new InvalidDataException("Catalog ID count differs from V9 export");
                for (var i = 0; i < accepted.Count; i++)
                {
                    if (!Guid.TryParse(ids.RootElement[i].GetString(), out var id) || accepted[i].Id != id)
                        throw new InvalidDataException($"Catalog order mismatch at {i}");
                }
            }
            _songs = accepted.ToArray();
            for (var i = 0; i < _songs.Length; i++) _byId[_songs[i].Id] = i;
            Ready = true;
            Status = new { state = "ready", count = _songs.Length, rejected,
                dimensions = Dimension, modelId = ModelId, analysisVersion = AnalysisVersion,
                sha256Verified = true, catalogOrderVerified = !string.IsNullOrWhiteSpace(cfg.CatalogIdsPath) };
            logger.LogInformation("ANEED music lobe loaded {Count} validated recordings ({Rejected} rejected).", _songs.Length, rejected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            logger.LogError(ex, "ANEED music lobe cannot load its trusted artifact");
            Status = new { state = "unavailable", count = 0, reason = ex.GetType().Name };
        }
    }

    public MusicHit? Find(Guid id) => _byId.TryGetValue(id, out var i) ? new(id, _songs[i].Artist, _songs[i].Title, _songs[i].Album, 1, "id") : null;
    internal double[]? Features(Guid id,bool normalized=false) => _byId.TryGetValue(id, out var i) ? Array.ConvertAll(normalized ? _songs[i].Vector : _songs[i].Raw, x => (double)x) : null;

    public IReadOnlyList<MusicHit>? Similar(Guid id, int limit, CancellationToken token = default)
    {
        if (!_byId.TryGetValue(id, out var index)) return null;
        var seed = _songs[index].Vector;
        return _songs.Where(s => s.Id != id)
            .Select(s => { token.ThrowIfCancellationRequested(); return new MusicHit(s.Id, s.Artist, s.Title, s.Album, Dot(seed, s.Vector), "clap_cosine"); })
            .OrderByDescending(s => s.Score).ThenBy(s => s.AneedId).Take(limit).ToArray();
    }

    public IReadOnlyList<MusicHit> Search(string query, int limit, CancellationToken token = default)
    {
        var terms = Tokens(query);
        if (terms.Count == 0) return [];
        return _songs.Select(s =>
        {
            token.ThrowIfCancellationRequested();
            var meta = Tokens(s.Artist + " " + s.Title + " " + s.Album);
            var desc = Tokens(s.Descriptors);
            var score = (3d * terms.Count(t => meta.Contains(t)) +
                terms.Count(t => desc.Contains(t))) / terms.Count;
            return new MusicHit(s.Id, s.Artist, s.Title, s.Album, score, "metadata_descriptor_overlap");
        }).Where(h => h.Score > 0).OrderByDescending(h => h.Score)
          .ThenBy(h => h.AneedId).Take(limit).ToArray();
    }

    private static HashSet<string> Tokens(string? text) =>
        Regex.Matches(text?.ToLowerInvariant() ?? "", "[a-z0-9]+")
            .Select(x => x.Value).ToHashSet(StringComparer.Ordinal);

    private static double Dot(float[] a, float[] b)
    {
        double score = 0;
        for (var i = 0; i < Dimension; i++) score += (double)a[i] * b[i];
        return score;
    }
}
