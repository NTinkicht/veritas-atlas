namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P1-06 slice 1: a tenant-scoped, read-only quality summary of the caller's publication revisions. It is
/// computed from the revision rows only (no free text, no ids, no other tenant), so the aggregate carries
/// nothing beyond counts.
/// </summary>
public interface ITenantQualitySummaryStore
{
    Task<TenantPublicationQualitySummary> GetPublicationSummaryAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken);

    /// <summary>VER-P1-06 slice 3: fetch-attempt outcome counts for the trailing window ending at <paramref name="asOfUtc"/>.</summary>
    Task<TenantRetrievalReliabilitySummary> GetRetrievalReliabilityAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken);
}

/// <summary>
/// <paramref name="ByState"/> always holds all six lifecycle states (zero when absent). A Published revision
/// "needs attention" when its public-reader facts say it should no longer be served as current: its evidence is
/// not Current, it is superseded, or its expiry has passed as of <paramref name="AsOfUtc"/>.
/// </summary>
public sealed record TenantPublicationQualitySummary(
    DateTime AsOfUtc,
    int TotalRevisions,
    IReadOnlyDictionary<string, int> ByState,
    int PublishedNeedingAttention,
    int PublishedEvidenceNotCurrent,
    int PublishedSuperseded,
    int PublishedExpired);

/// <summary>
/// Fetch attempts whose <c>AttemptedAtUtc</c> falls in (<paramref name="WindowStartUtc"/>, <paramref name="AsOfUtc"/>].
/// <paramref name="FailedByClass"/> always holds every failure class (zero when absent). Counts only: no source
/// ids, URIs or attempt keys.
/// </summary>
public sealed record TenantRetrievalReliabilitySummary(
    DateTime AsOfUtc,
    DateTime WindowStartUtc,
    int TotalAttempts,
    int Succeeded,
    int Failed,
    IReadOnlyDictionary<string, int> FailedByClass);
