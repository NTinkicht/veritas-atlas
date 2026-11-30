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
}

/// <summary>Digests and ids only: no bytes, URI or idempotency key.</summary>
public sealed record ChangedSourceRevision(
    Guid SourceId,
    Guid LatestRetrievalId,
    string LatestSha256,
    Guid PreviousRetrievalId,
    string PreviousSha256,
    int DigestTransitions);
