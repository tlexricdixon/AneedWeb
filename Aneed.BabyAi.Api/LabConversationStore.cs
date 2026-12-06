using System.Text.Json;

namespace Aneed.BabyAi.Api;

public sealed record LabExchangeRecord(
    Guid SessionId, Guid ExchangeId, DateTimeOffset TimestampUtc,
    string TLexMessage, string LunaReply, string LunaModel, string ReviewStatus,
    string? ExperimentVersion = null, int? Turn = null, string[]? Sources = null, bool? Repeated = null);
public sealed record LabReviewRecord(Guid ExchangeId, DateTimeOffset TimestampUtc, string Status, string? Notes);
public sealed record LabReviewRequest(Guid ExchangeId, string Status, string? Notes = null);

/// <summary>
/// Opt-in local JSONL experiment log. No automatic training or background recording.
/// Stores only the exchanged messages, not API keys, full system prompts, or private catalog.
/// </summary>
public sealed class LabConversationStore(IConfiguration configuration)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string FilePath => Path.Combine(
        Path.GetFullPath(configuration["BabyAi:LabTranscriptDirectory"] ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ANEED", "BabyAiLab")),
        "conversations.jsonl");

    public string DirectoryPath => Path.GetDirectoryName(FilePath)!;

    public async Task<Guid> SaveAsync(LunaExchangeRequest request, LunaExchangeResponse reply, CancellationToken ct,
        string? experimentVersion = null, int? turn = null, string[]? sources = null, bool? repeated = null)
    {
        var exchangeId = Guid.NewGuid();
        var record = new LabExchangeRecord(request.SessionId, exchangeId, DateTimeOffset.UtcNow,
            request.Message, reply.Reply, reply.Model, "pending",
            experimentVersion, turn, sources, repeated);
        await AppendAsync(new { type = "exchange", value = record }, ct);
        return exchangeId;
    }

    public async Task AddReviewAsync(LabReviewRequest review, CancellationToken ct)
    {
        if (review.ExchangeId == Guid.Empty ||
            review.Status is not ("approved" or "rejected") ||
            (review.Notes?.Length ?? 0) > 500)
            throw new ArgumentException("Invalid review.");
        await AppendAsync(new { type = "review", value = new LabReviewRecord(
            review.ExchangeId, DateTimeOffset.UtcNow, review.Status, review.Notes) }, ct);
    }

    private async Task AppendAsync<T>(T entry, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            // Append complete JSON lines under a process-wide lock.
            await using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write,
                FileShare.Read, bufferSize: 4096, useAsync: true);
            await using var writer = new StreamWriter(stream);
            await writer.WriteLineAsync(JsonSerializer.Serialize(entry).AsMemory(), ct);
            await writer.FlushAsync(ct);
        }
        finally { _gate.Release(); }
    }
}
