namespace VeritasAtlas.Application.Interfaces;

/// <summary>Deterministic revision status of one source, derived only from stored raw retrievals.</summary>
public enum SourceRevisionStatus
{
    /// <summary>No retrieval is stored for the source.</summary>
    None,

    /// <summary>Exactly one retrieval: nothing to compare yet, so no change alert.</summary>
    Baseline,

    /// <summary>The newest two retrievals share a digest: any alert is suppressed.</summary>
    Unchanged,

    /// <summary>The newest two retrievals differ in digest.</summary>
    Changed
}

public sealed record SourceRevisionChange(
    SourceRevisionStatus Status,
    Guid? LatestRetrievalId,
    string? LatestSha256,
    Guid? PreviousRetrievalId,
    string? PreviousSha256,
    int DigestTransitions);

/// <summary>
/// VER-P1-03 (#426): pure revision detection. Compares content digests only, never retrieval time or
/// URI, so replays and re-fetches of identical bytes cannot raise a change. Input is newest first.
/// </summary>
public static class SourceRevisionChangeDetector
{
    public static SourceRevisionChange Detect(IReadOnlyList<TenantRawRetrievalModel> newestFirst)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        if (newestFirst.Count == 0)
            return new SourceRevisionChange(SourceRevisionStatus.None, null, null, null, null, 0);

        var latest = newestFirst[0];
        var transitions = 0;
        for (var i = 0; i + 1 < newestFirst.Count; i++)
            if (!string.Equals(newestFirst[i].ContentSha256, newestFirst[i + 1].ContentSha256, StringComparison.Ordinal))
                transitions++;

        if (newestFirst.Count == 1)
            return new SourceRevisionChange(SourceRevisionStatus.Baseline, latest.Id, latest.ContentSha256, null, null, 0);

        var previous = newestFirst[1];
        var status = string.Equals(latest.ContentSha256, previous.ContentSha256, StringComparison.Ordinal)
            ? SourceRevisionStatus.Unchanged
            : SourceRevisionStatus.Changed;
        return new SourceRevisionChange(
            status, latest.Id, latest.ContentSha256, previous.Id, previous.ContentSha256, transitions);
    }
}
