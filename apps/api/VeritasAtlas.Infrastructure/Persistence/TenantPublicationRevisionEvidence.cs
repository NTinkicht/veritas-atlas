namespace VeritasAtlas.Infrastructure.Persistence;

/// <summary>
/// Append-only binding of a tenant-scoped <c>ev1:</c> evidence reference to a publication revision (VER-P0-16 gap 1, slice 1, #509).
/// A row exists only if the reference is a verified evidence reference of the same tenant and the revision was a Draft when it
/// was written; the schema refuses UPDATE, DELETE and TRUNCATE. The claim-policy flags mirror <c>SourceFreshnessClaimPolicy</c>
/// so a later serve-time validation (slice 2) evaluates freshness exactly as the author declared it.
/// </summary>
public sealed class TenantPublicationRevisionEvidence
{
    public Guid TenantId { get; set; }

    public Guid RevisionId { get; set; }

    public string EvidenceRef { get; set; } = string.Empty;

    public bool FreshnessRequired { get; set; } = true;

    public bool HistoricalEvidenceAllowed { get; set; }

    public bool HistoricalTimeContextPreserved { get; set; }

    public string AddedBySubject { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}
