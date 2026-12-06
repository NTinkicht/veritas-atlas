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

    /// <summary>VER-P1-06 slice 5: parse-run outcome counts for the trailing window ending at <paramref name="asOfUtc"/>.</summary>
    Task<TenantParseReliabilitySummary> GetParseReliabilityAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken);

    /// <summary>VER-P1-06 slice 8: how many investigations have collected verified evidence.</summary>
    Task<TenantCoverageSummary> GetCoverageAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken);
}

/// <summary>
/// <paramref name="ByState"/> always holds all six lifecycle states (zero when absent). A Published revision
/// "needs attention" when its public-reader facts say it should no longer be served as current: its evidence is
/// not Current, it is superseded, or its expiry has passed as of <paramref name="AsOfUtc"/>.
/// <paramref name="PublishedDisclosingContradiction"/> counts Published revisions with at least one citation that
/// carries a contradiction disclosure (VER-P1-06 slice 4); it is a count only.
/// <paramref name="SubmittedUnassigned"/> counts Submitted revisions with no assigned reviewer and
/// <paramref name="OpenDisputes"/> counts editorial disputes not yet resolved (VER-P1-06 slice 7, review queue).
/// </summary>
public sealed record TenantPublicationQualitySummary(
    DateTime AsOfUtc,
    int TotalRevisions,
    IReadOnlyDictionary<string, int> ByState,
    int PublishedNeedingAttention,
    int PublishedEvidenceNotCurrent,
    int PublishedSuperseded,
    int PublishedExpired,
    int PublishedDisclosingContradiction = 0,
    int SubmittedUnassigned = 0,
    int OpenDisputes = 0);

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

/// <summary>
/// Parse runs whose <c>StartedAtUtc</c> falls in (<paramref name="WindowStartUtc"/>, <paramref name="AsOfUtc"/>].
/// <paramref name="FailedByClass"/> always holds every parse failure class (zero when absent). Counts only: no
/// retrieval ids, run keys or evidence references.
/// </summary>
public sealed record TenantParseReliabilitySummary(
    DateTime AsOfUtc,
    DateTime WindowStartUtc,
    int TotalRuns,
    int ParsedUnverified,
    int Failed,
    IReadOnlyDictionary<string, int> FailedByClass);

/// <summary>
/// Research coverage of the caller tenant: <paramref name="InvestigationsWithEvidence"/> counts investigations that
/// have at least one collected evidence item, <paramref name="EvidenceItems"/> the collected items overall. Counts
/// only: no investigation ids, titles, subjects or notes.
/// </summary>
public sealed record TenantCoverageSummary(
    DateTime AsOfUtc,
    int TotalInvestigations,
    int InvestigationsWithEvidence,
    int InvestigationsWithoutEvidence,
    int EvidenceItems);
