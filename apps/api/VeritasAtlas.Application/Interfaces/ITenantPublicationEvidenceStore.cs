namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P0-16 gap 1, slice 1 (#509): tenant-scoped, append-only evidence references of a publication revision. Only a Draft may
/// gain references, every reference must be a verified evidence reference of the caller's tenant, and a revision of another
/// tenant is indistinguishable from an unknown one. Nothing here changes what is publicly served (slice 2).
/// </summary>
public interface ITenantPublicationEvidenceStore
{
    Task<PublicationEvidenceAddResult> AddAsync(
        Guid tenantId, Guid revisionId, PublicationEvidenceReferenceInput input, string actor, CancellationToken cancellationToken);

    /// <summary>Null when the revision is unknown to the tenant.</summary>
    Task<IReadOnlyList<PublicationEvidenceReferenceModel>?> ListAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken);
}

public static class PublicationEvidenceLimits
{
    public const int MaxPerRevision = 50;
    public const int EvidenceRefLength = 68; // "ev1:" + 64 lowercase hex
}

public sealed record PublicationEvidenceReferenceInput(
    string EvidenceRef, bool FreshnessRequired, bool HistoricalEvidenceAllowed, bool HistoricalTimeContextPreserved);

public sealed record PublicationEvidenceReferenceModel(
    string EvidenceRef, bool FreshnessRequired, bool HistoricalEvidenceAllowed, bool HistoricalTimeContextPreserved,
    string AddedBy, DateTime CreatedAtUtc);

public enum PublicationEvidenceAddOutcome { Added, Replayed, NotFound, NotDraft, EvidenceNotFound, PolicyConflict, LimitReached }

public sealed record PublicationEvidenceAddResult(PublicationEvidenceAddOutcome Outcome, PublicationEvidenceReferenceModel? Reference);
