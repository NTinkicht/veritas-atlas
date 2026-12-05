namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P1-03: tenant-scoped, read-only discovery of sources whose newest two stored retrievals differ in digest.
/// Nothing is written and no scheduler is involved, so it can never replace the mandatory P0 pre-serve freshness checks.
/// </summary>
public interface ITenantSourceRevisionChangeStore
{
    /// <summary>
    /// Sources of <paramref name="tenantId"/> with status <see cref="SourceRevisionStatus.Changed"/>, ordered by the
    /// source id, at most <paramref name="maxSources"/>. Another tenant's sources are never returned.
    /// </summary>
    Task<IReadOnlyList<ChangedSourceRevision>> ListChangedAsync(
        Guid tenantId, int maxSources, CancellationToken cancellationToken);

    /// <summary>
    /// Collected investigation evidence of <paramref name="tenantId"/> whose verified retrieval belongs to a currently
    /// changed source but is not that source's latest retrieval, ordered by investigation then evidence item id, at most
    /// <paramref name="maxItems"/>. Read-only; ids only.
    /// </summary>
    Task<IReadOnlyList<AffectedEvidenceItem>> ListAffectedEvidenceAsync(
        Guid tenantId, int maxChangedSources, int maxItems, CancellationToken cancellationToken);
}

/// <summary>Ids only: no note, bytes, URI or collector subject.</summary>
public sealed record AffectedEvidenceItem(
    Guid InvestigationId,
    Guid EvidenceItemId,
    Guid SourceId,
    Guid BasisRetrievalId,
    Guid LatestRetrievalId);

/// <summary>Digests and ids only: no bytes, URI or idempotency key.</summary>
public sealed record ChangedSourceRevision(
    Guid SourceId,
    Guid LatestRetrievalId,
    string LatestSha256,
    Guid PreviousRetrievalId,
    string PreviousSha256,
    int DigestTransitions);
