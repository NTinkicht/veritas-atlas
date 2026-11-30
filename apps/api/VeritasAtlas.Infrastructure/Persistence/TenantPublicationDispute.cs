namespace VeritasAtlas.Infrastructure.Persistence;

/// <summary>
/// One tracked dispute of an editorial decision of a publication revision (VER-P1-02 slice 4). The schema
/// refuses delete and truncate, refuses a decision that is not of the same tenant and revision, and allows
/// exactly one update per row: Open to Resolved by a subject other than the opener, touching nothing else.
/// </summary>
public sealed class TenantPublicationDispute
{
    public Guid TenantId { get; set; }

    public Guid Id { get; set; }

    public Guid RevisionId { get; set; }

    /// <summary>Caller-chosen idempotency key, unique per (tenant, revision).</summary>
    public Guid ClientKey { get; set; }

    /// <summary>Version of the disputed decision in the revision's transition ledger.</summary>
    public long DecisionVersion { get; set; }

    public string OpenedBySubject { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public DateTime OpenedAtUtc { get; set; }

    public string? ResolvedBySubject { get; set; }

    public string? ResolutionNote { get; set; }

    public DateTime? ResolvedAtUtc { get; set; }
}
