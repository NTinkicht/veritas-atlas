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
    string? PolicyVersion, string? Jurisdiction, string? SourceType,
    DateTime? LastSuccessAtUtc = null, DateTime? LastFailureAtUtc = null, int ConsecutiveFailures = 0,
    int? LastFailureHttpStatus = null, string? LastFailureClass = null)
{
    /// <summary>The trusted URL a refresh may fetch, or null when the registered key is not one (fail closed).</summary>
    public string? RefreshLocator => SourceRefreshLocator.FromCanonicalKey(CanonicalKey);
}

/// <summary>
/// The canonical key is a free-form registry identity (it may be e.g. <c>gazette.example/register</c>).
/// Only a key that is itself an absolute http(s) URL with a host and no embedded credentials is
/// trusted as a refresh locator; anything else is never handed to the fetcher. No schema change.
/// </summary>
public static class SourceRefreshLocator
{
    public static string? FromCanonicalKey(string? canonicalKey)
    {
        if (string.IsNullOrWhiteSpace(canonicalKey) || canonicalKey != canonicalKey.Trim()
            || canonicalKey.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        if (!Uri.TryCreate(canonicalKey, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        return canonicalKey;
    }
}

/// <summary>
/// Process-local exact retry deadlines (publisher Retry-After honoured as returned by the fetcher).
/// Bounded; a restart loses them and the ledger-derived backoff floor applies.
/// </summary>
public sealed class RefreshRetryDeadlines
{
    private const int MaxEntries = 4096;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, Guid), DateTime> _due = new();

    public void Set(Guid tenantId, Guid sourceId, DateTime dueUtc)
    {
        if (_due.Count >= MaxEntries) _due.Clear();
        _due[(tenantId, sourceId)] = dueUtc;
    }

    public void Clear(Guid tenantId, Guid sourceId) => _due.TryRemove((tenantId, sourceId), out _);

    public DateTime? Get(Guid tenantId, Guid sourceId) => _due.TryGetValue((tenantId, sourceId), out var d) ? d : null;
}

public interface IRefreshCandidateStore
{
    /// <summary>Sources of every tenant that have a current fetch policy and a usable http(s) refresh locator (keys the locator rules reject are skipped, paging past them),
    /// never-attempted first then least-recently-attempted (retrieval, success or failure) first, at most <paramref name="limit"/>. Raw bytes are never read.</summary>
    Task<IReadOnlyList<RefreshCandidate>> ListWithPolicyAsync(int limit, CancellationToken cancellationToken);

    /// <summary>One tenant's source, or null when unknown or another tenant's.</summary>
    Task<RefreshCandidate?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken);
}

public enum SourceRefreshOutcome { Fetched, SourceNotFound, NoFetchPolicy, NoRefreshLocator }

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
    private readonly RefreshRetryDeadlines _deadlines;

    public SourceRefreshRunner(
        IRefreshCandidateStore store, IRawSourceFetcher fetcher, ISourceFreshnessPolicyResolver policies, TimeProvider time,
        RefreshRetryDeadlines? deadlines = null)
    {
        _deadlines = deadlines ?? new RefreshRetryDeadlines();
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
            if (c.RefreshLocator is null) continue; // not a refreshable locator: never scheduled, never fetched
            var resolved = await _policies.ResolveAsync(c.TenantId, c.SourceId, cancellationToken);
            // A successful attempt on unchanged bytes (Duplicate) stores no new raw retrieval but is a refresh.
            var last = Latest(c.LastRetrievedAtUtc, c.LastSuccessAtUtc);
            DateTime? notBefore = null;
            if (c.LastFailureAtUtc is { } failedAt && (c.LastSuccessAtUtc is not { } ok || failedAt > ok))
                notBefore = ScheduledRefreshBackoff.NotBeforeUtc(failedAt, c.ConsecutiveFailures, c.LastFailureHttpStatus, c.LastFailureClass);
            if (_deadlines.Get(c.TenantId, c.SourceId) is { } exact && (notBefore is null || exact > notBefore)) notBefore = exact;
            inputs.Add(new RefreshDueInput(
                c.TenantId, c.SourceId, last, resolved?.RegistryPolicy?.MaxRetrievalAgeSeconds, notBefore,
                Latest(last, c.LastFailureAtUtc)));
        }

        var due = ScheduledRefreshSelector.SelectDue(inputs, now, options.DefaultMaxAgeSeconds, options.BatchSize);
        var bySource = candidates.Where(c => c.RefreshLocator is not null).ToDictionary(c => (c.TenantId, c.SourceId));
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
        if (candidate.RefreshLocator is null) return new SourceRefreshResult(SourceRefreshOutcome.NoRefreshLocator, null);
        return new SourceRefreshResult(
            SourceRefreshOutcome.Fetched, await FetchAsync(candidate, attemptKey, actorSubject, cancellationToken));
    }

    private static DateTime? Latest(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private async Task<RawSourceFetchResult> FetchAsync(
        RefreshCandidate c, string attemptKey, string actor, CancellationToken cancellationToken)
    {
        var result = await FetchCoreAsync(c, attemptKey, actor, cancellationToken);
        if (result.Status == RawSourceFetchStatus.RetryLater && result.RetryDueAtUtc is { } due)
            _deadlines.Set(c.TenantId, c.SourceId, due.UtcDateTime);
        else if (result.Status is RawSourceFetchStatus.Stored or RawSourceFetchStatus.Duplicate)
            _deadlines.Clear(c.TenantId, c.SourceId);
        return result;
    }

    private Task<RawSourceFetchResult> FetchCoreAsync(
        RefreshCandidate c, string attemptKey, string actor, CancellationToken cancellationToken) =>
        _fetcher.FetchAsync(
            c.TenantId,
            new RawSourceFetchRequest(
                // The registered locator, never the last final URI: a redirecting source must be re-resolved each refresh.
                c.SourceId, attemptKey, c.RefreshLocator!,
                new FetchExpectation(c.PolicyVersion!, c.Jurisdiction!, c.SourceType!),
                new SourceFetchLimits(TenantRawRetrievalLimits.MaxRawBytes, MaxTotalDuration)),
            actor, cancellationToken);
}
