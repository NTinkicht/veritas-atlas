namespace VeritasAtlas.Domain.Provenance;

/// <summary>One source as the refresh scheduler sees it; times are the last stored retrieval.</summary>
public sealed record RefreshDueInput(
    Guid TenantId, Guid SourceId, DateTime? LastRetrievedAtUtc, long? MaxAgeSeconds, DateTime? NotBeforeUtc = null, DateTime? LastAttemptedAtUtc = null)
{
    /// <summary>Most recent sign of an attempt (retrieval, success or failure); null only when never attempted.</summary>
    public DateTime? EffectiveAttemptAtUtc =>
        LastAttemptedAtUtc is not { } a ? LastRetrievedAtUtc : LastRetrievedAtUtc is not { } r ? a : a > r ? a : r;
}

/// <summary>
/// VER-P0-06/VER-P1-03 slice 1 (#477): pure, deterministic choice of which sources a scheduled
/// refresh should fetch. No clock, network or I/O: the instant is an explicit input. A source is
/// due when it was never retrieved, or when its last retrieval (or last successful fetch attempt, which includes an unchanged duplicate) is at least its maximum age old
/// (the registry freshness policy's age when resolved, else the configured default). A last
/// retrieval that is not UTC cannot be compared and is never due (fail closed). This is a
/// scheduling hint only; it never decides whether evidence may be served (the pre-serve gate does).
/// </summary>
public static class ScheduledRefreshSelector
{
    public static IReadOnlyList<RefreshDueInput> SelectDue(
        IEnumerable<RefreshDueInput>? candidates, DateTime nowUtc, long defaultMaxAgeSeconds, int batchSize)
    {
        if (candidates is null || batchSize <= 0 || defaultMaxAgeSeconds <= 0 || nowUtc.Kind != DateTimeKind.Utc)
            return [];

        return candidates
            .Where(c => IsDue(c, nowUtc, defaultMaxAgeSeconds))
            // Never-attempted first, then least-recently-attempted (failures included): a source that keeps
            // failing yields to the others each tick instead of being re-selected forever under a small batch.
            .OrderBy(c => c.EffectiveAttemptAtUtc is null ? 0 : 1)
            .ThenBy(c => c.EffectiveAttemptAtUtc)
            .ThenBy(c => c.TenantId)
            .ThenBy(c => c.SourceId)
            .Take(batchSize)
            .ToList();
    }

    public static bool IsDue(RefreshDueInput candidate, DateTime nowUtc, long defaultMaxAgeSeconds)
    {
        // A retry deadline (publisher Retry-After or failure backoff) always wins: even a never-retrieved
        // source is not fetched again before it. An unknown-zone deadline cannot be compared: not due.
        if (candidate.NotBeforeUtc is { } notBefore && (notBefore.Kind != DateTimeKind.Utc || nowUtc < notBefore))
            return false;
        if (candidate.LastRetrievedAtUtc is not { } last) return true;
        if (last.Kind != DateTimeKind.Utc) return false;
        var maxAge = candidate.MaxAgeSeconds is > 0 ? candidate.MaxAgeSeconds.Value : defaultMaxAgeSeconds;
        return (nowUtc - last).TotalSeconds >= maxAge;
    }
}
