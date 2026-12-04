using System.Collections.Concurrent;

namespace Aneed.BabyAi.Api;

public sealed record DuetRunRequest(int Turns = 20, string Seed = "Hello Luna. Let's talk about music and learning to listen.", string Version = "v8");
public sealed record DuetLine(int Turn, string Speaker, string Text, DateTimeOffset AtUtc, Guid? ExchangeId = null, string[]? Sources = null, bool Repeated = false);
public sealed record DuetRunStatus(Guid RunId, Guid SessionId, string State, int RequestedTurns,
    int CompletedTurns, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc,
    string? Error, DuetLine[] Lines, string Version, int RepeatedTLexReplies);

/// <summary>
/// Bounded, user-triggered local experiment. One run at a time, 10-20 messages total.
/// Each TLex/Luna pair is saved immediately; app restart stops an unfinished run.
/// Never updates model weights or invokes SAM/playback.
/// </summary>
public sealed class DuetRuns(
    NativeTLex tlex, LunaLab luna, LabConversationStore store, V9Context v9,
    IHostApplicationLifetime lifetime, ILogger<DuetRuns> logger)
{
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<Guid, Run> _runs = new();
    private Guid? _active;

    private sealed class Run
    {
        public readonly object Sync = new();
        public required Guid Id;
        public required Guid SessionId;
        public required int RequestedTurns;
        public required DateTimeOffset Started;
        public required string Version;
        public string State = "running";
        public DateTimeOffset? Finished;
        public string? Error;
        public List<DuetLine> Lines = [];
        public CancellationTokenSource Cancel = new();
    }

    public bool TryStart(DuetRunRequest request, out DuetRunStatus? status, out string? error)
    {
        status = null; error = null;
        if (request.Turns is < 10 or > 20 || request.Turns % 2 != 0 ||
            string.IsNullOrWhiteSpace(request.Seed) || request.Seed.Length > 600 || request.Version is not ("v8" or "v9"))
        {
            error = "Turns must be even from 10 to 20, seed 1-600 characters, version v8 or v9.";
            return false;
        }
        if (!tlex.Ready || !luna.Configured)
        {
            error = !tlex.Ready ? tlex.Detail : "OPENAI_API_KEY is missing.";
            return false;
        }
        Run run;
        lock (_sync)
        {
            if (_active is Guid active && _runs.TryGetValue(active, out var existing))
            {
                lock (existing.Sync)
                    if (existing.State == "running")
                    {
                        error = "Another local duet is running; wait or cancel it.";
                        return false;
                    }
            }
            run = new Run {
                Id = Guid.NewGuid(), SessionId = Guid.NewGuid(),
                RequestedTurns = request.Turns, Started = DateTimeOffset.UtcNow,
                Version = request.Version
            };
            _runs[run.Id] = run;
            _active = run.Id;
            // Keep at most 20 completed run snapshots in process memory.
            foreach (var old in _runs.Values.Where(x => x.State != "running")
                         .OrderByDescending(x => x.Started).Skip(20).ToArray())
                _runs.TryRemove(old.Id, out _);
            status = Snapshot(run);
        }
        // Explicit opt-in creates precisely one finite local task; no recurrence.
        _ = Task.Run(() => ExecuteAsync(run, request.Seed), CancellationToken.None);
        return true;
    }

    public DuetRunStatus? Get(Guid id) =>
        _runs.TryGetValue(id, out var run) ? Snapshot(run) : null;

    public bool Cancel(Guid id)
    {
        if (!_runs.TryGetValue(id, out var run)) return false;
        lock (run.Sync) { if (run.State != "running") return false; }
        try { run.Cancel.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    private static DuetRunStatus Snapshot(Run run)
    {
        lock (run.Sync)
            return new(run.Id, run.SessionId, run.State, run.RequestedTurns,
                run.Lines.Count, run.Started, run.Finished, run.Error, run.Lines.ToArray(),
                run.Version, run.Lines.Count(x => x.Speaker == "TLex" && x.Repeated));
    }

    private async Task ExecuteAsync(Run run, string seed)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(run.Cancel.Token,
            lifetime.ApplicationStopping);
        // An upper bound avoids indefinite runs if an inference call stalls.
        linked.CancelAfter(TimeSpan.FromMinutes(30));
        var ct = linked.Token;
        var input = seed;
        var dialogue = new List<LunaLine>();
        var priorTLex = new List<string>();
        try
        {
            for (var pair = 0; pair < run.RequestedTurns / 2; pair++)
            {
                ct.ThrowIfCancellationRequested();
                // Pass the most recent dialogue to TLex instead of resetting context each round.
                var recent = dialogue.TakeLast(6).ToArray();
                var context = run.Version == "v9" ? v9.Build(seed, input, recent, priorTLex, ct) : null;
                var (tlexReply, _) = await tlex.GenerateAsync(context?.Text ?? input, ct,
                    context is null ? recent : null);
                var repeated = priorTLex.Any(x => string.Equals(x.Trim(), tlexReply.Trim(), StringComparison.OrdinalIgnoreCase));
                priorTLex.Add(tlexReply);
                var tlexLine = new LunaLine("TLex", tlexReply);
                var lunaRequest = new LunaExchangeRequest(run.SessionId, tlexReply,
                    dialogue.TakeLast(10).ToArray(), SaveTranscript: true);
                lock (run.Sync)
                    run.Lines.Add(new DuetLine(pair * 2 + 1, "TLex", tlexReply, DateTimeOffset.UtcNow,
                        Sources: context?.Sources, Repeated: repeated));
                dialogue.Add(tlexLine);
                // The recent history is supplied without the current TLex message (passed separately).
                var lunaReply = await luna.ReplyAsync(lunaRequest, ct);
                var exchangeId = await store.SaveAsync(lunaRequest, lunaReply, ct,
                    experimentVersion: run.Version, turn: pair * 2 + 1,
                    sources: context?.Sources, repeated: repeated);
                lock (run.Sync)
                    run.Lines.Add(new DuetLine(pair * 2 + 2, "Luna",
                        lunaReply.Reply, DateTimeOffset.UtcNow, exchangeId));
                dialogue.Add(new LunaLine("Luna", lunaReply.Reply));
                input = lunaReply.Reply;
            }
            lock (run.Sync) { run.State = "completed"; run.Finished = DateTimeOffset.UtcNow; }
        }
        catch (OperationCanceledException)
        {
            lock (run.Sync)
            {
                run.State = "cancelled";
                run.Finished = DateTimeOffset.UtcNow;
                run.Error = "Stopped by cancellation, timeout, or application shutdown.";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "TLex/Luna bounded duet {RunId} failed", run.Id);
            lock (run.Sync)
            {
                run.State = "failed";
                run.Finished = DateTimeOffset.UtcNow;
                run.Error = "Run stopped. Inspect local API logs for the cause.";
            }
        }
        finally { run.Cancel.Dispose(); }
    }
}
