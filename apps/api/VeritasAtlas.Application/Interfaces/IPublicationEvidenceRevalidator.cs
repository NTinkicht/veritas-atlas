namespace VeritasAtlas.Application.Interfaces;

/// <summary>Server-derived standing of the evidence bound to a publication revision at the instant of evaluation.</summary>
public enum PublicationEvidenceStanding
{
    /// <summary>No evidence reference is bound to the revision.</summary>
    NoEvidence,

    /// <summary>At least one bound reference failed validation (missing, other tenant, digest, provenance, stale, unknown).</summary>
    Invalid,

    /// <summary>Every bound reference validated and is current.</summary>
    Current,

    /// <summary>Every bound reference validated; at least one is non-current under its explicit historical policy.</summary>
    Historical,
}

/// <summary>
/// VER-P0-16 gap 1, slice 2 (#511): re-runs the tenant-scoped <see cref="IClaimEvidenceValidationService"/> over every
/// evidence reference bound to a publication revision (#509), on the server clock, each time it is called. Never repairs,
/// refreshes or substitutes evidence.
/// </summary>
public interface IPublicationEvidenceRevalidator
{
    Task<PublicationEvidenceStanding> RevalidateAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken);
}

/// <summary>
/// VER-P0-16 gap 2 (#513): stable refusal codes of the Approve and Publish transitions when the evidence bound to the revision
/// does not revalidate. The refusal changes no state and writes no transition row.
/// </summary>
public static class PublicationEvidenceDenials
{
    /// <summary>At least one bound evidence reference failed revalidation on the server clock (Approve and Publish).</summary>
    public const string EvidenceInvalid = "evidence_invalid";

    /// <summary>A freshness-required revision has no bound evidence or its evidence is not current (Publish).</summary>
    public const string EvidenceNotCurrent = "evidence_not_current";
}
