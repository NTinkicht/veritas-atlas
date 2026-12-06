using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P1-03 slice 1 (#477): bounded configuration of the optional scheduled source refresh. It is
/// OFF by default; turning it off never affects the pre-serve freshness gate, which does not read it.
/// </summary>
public sealed record ScheduledRefreshOptions(
    bool Enabled = false, int IntervalSeconds = 3600, int BatchSize = 5, long DefaultMaxAgeSeconds = 86400)
{
    public const int MinIntervalSeconds = 60;
    public const int MaxIntervalSeconds = 86400;
    public const int MaxBatchSize = 50;
    public const long MinDefaultMaxAgeSeconds = 3600;
    public const long MaxDefaultMaxAgeSeconds = 365L * 86400;
    /// <summary>Upper bound of sources read per tick.</summary>
    public const int MaxCandidatesScanned = 500;

    public ScheduledRefreshOptions Normalize() => new(
        Enabled,
        Math.Clamp(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds),
        Math.Clamp(BatchSize, 1, MaxBatchSize),
        Math.Clamp(DefaultMaxAgeSeconds, MinDefaultMaxAgeSeconds, MaxDefaultMaxAgeSeconds));
}

/// <summary>A registered source with its current fetch policy (null fields when it has none).</summary>
public sealed record RefreshCandidate(
    Guid TenantId, Guid SourceId, string CanonicalKey, DateTime? LastRetrievedAtUtc, string? LastFinalUri,
    string? PolicyVersion, string? Jurisdiction, string? SourceType);

public interface IRefreshCandidateStore
{
    /// <summary>Sources of every tenant that have a current fetch policy, never-retrieved first then
    /// oldest retrieval first, at most <paramref name="limit"/>. Raw bytes are never read.</summary>
    Task<IReadOnlyList<RefreshCandidate>> ListWithPolicyAsync(int limit, CancellationToken cancellationToken);

    /// <summary>One tenant's source, or null when unknown or another tenant's.</summary>
    Task<RefreshCandidate?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken);
}

public enum SourceRefreshOutcome { Fetched, SourceNotFound, NoFetchPolicy }

public sealed record SourceRefreshResult(SourceRefreshOutcome Outcome, RawSourceFetchResult? Fetch);

public sealed record ScheduledRefreshSummary(int Scanned, int Due, int Attempted, int Failed);

/// <summary>
/// Enqueues refreshes through the one existing retrieval path (<see cref="IRawSourceFetcher"/>:
/// destination policy, limits, ledgers and audit all apply). It adds no fetch code of its own.
/// </summary>
public sealed class SourceRefreshRunner
{
    public const string ScheduledActor = "system:scheduled-refresh";
    public static readonly TimeSpan MaxTotalDuration = TimeSpan.FromSeconds(30);

    private readonly IRefreshCandidateStore _store;
    private readonly IRawSourceFetcher _fetcher;
    private readonly ISourceFreshnessPolicyResolver _policies;
    private readonly TimeProvider _time;

    public SourceRefreshRunner(
        IRefreshCandidateStore store, IRawSourceFetcher fetcher, ISourceFreshnessPolicyResolver policies, TimeProvider time)
    {
        _store = store;
        _fetcher = fetcher;
        _policies = policies;
        _time = time;
    }

    /// <summary>One tick. Does nothing at all when the options are disabled.</summary>
    public async Task<ScheduledRefreshSummary> RunOnceAsync(ScheduledRefreshOptions options, CancellationToken cancellationToken)
    {
        if (!options.Enabled) return new ScheduledRefreshSummary(0, 0, 0, 0);
        options = options.Normalize();

        var now = _time.GetUtcNow().UtcDateTime;
        var candidates = await _store.ListWithPolicyAsync(ScheduledRefreshOptions.MaxCandidatesScanned, cancellationToken);
        var inputs = new List<RefreshDueInput>(candidates.Count);
        foreach (var c in candidates)
        {
            var resolved = await _policies.ResolveAsync(c.TenantId, c.SourceId, cancellationToken);
            inputs.Add(new RefreshDueInput(c.TenantId, c.SourceId, c.LastRetrievedAtUtc, resolved?.RegistryPolicy?.MaxRetrievalAgeSeconds));
        }

        var due = ScheduledRefreshSelector.SelectDue(inputs, now, options.DefaultMaxAgeSeconds, options.BatchSize);
        var bySource = candidates.ToDictionary(c => (c.TenantId, c.SourceId));
        var bucket = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds() / options.IntervalSeconds;
        int attempted = 0, failed = 0;
        foreach (var d in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await FetchAsync(bySource[(d.TenantId, d.SourceId)], $"scheduled-{d.SourceId:N}-{bucket}", ScheduledActor, cancellationToken);
                attempted++;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
            }
        }
        return new ScheduledRefreshSummary(candidates.Count, due.Count, attempted, failed);
    }

    /// <summary>Admin "refresh now" for one tenant source; the tenant is the caller's, never a parameter of the source.</summary>
    public async Task<SourceRefreshResult> RefreshNowAsync(
        Guid tenantId, Guid sourceId, string attemptKey, string actorSubject, CancellationToken cancellationToken)
    {
        var candidate = await _store.GetAsync(tenantId, sourceId, cancellationToken);
        if (candidate is null) return new SourceRefreshResult(SourceRefreshOutcome.SourceNotFound, null);
        if (candidate.PolicyVersion is null) return new SourceRefreshResult(SourceRefreshOutcome.NoFetchPolicy, null);
        return new SourceRefreshResult(
            SourceRefreshOutcome.Fetched, await FetchAsync(candidate, attemptKey, actorSubject, cancellationToken));
    }

    private Task<RawSourceFetchResult> FetchAsync(
        RefreshCandidate c, string attemptKey, string actor, CancellationToken cancellationToken) =>
        _fetcher.FetchAsync(
            c.TenantId,
            new RawSourceFetchRequest(
                c.SourceId, attemptKey, c.LastFinalUri ?? c.CanonicalKey,
                new FetchExpectation(c.PolicyVersion!, c.Jurisdiction!, c.SourceType!),
                new SourceFetchLimits(TenantRawRetrievalLimits.MaxRawBytes, MaxTotalDuration)),
            actor, cancellationToken);
}
