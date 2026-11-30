namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P1-02 slice 4: tracked disputes of an editorial decision (a lifecycle transition) of a publication
/// revision. A dispute is opened once, resolved once (Open to Resolved, never back), and never changes what
/// any role may do in the lifecycle. Disputes are tenant-internal and never reach the public reader.
/// </summary>
public interface ITenantPublicationDisputeStore
{
    Task<DisputeOpenResult> OpenAsync(
        Guid tenantId, Guid revisionId, Guid clientKey, long decisionVersion, string reason, string opener,
        CancellationToken cancellationToken);

    Task<DisputeResolveResult> ResolveAsync(
        Guid tenantId, Guid revisionId, Guid disputeId, string note, string resolver, CancellationToken cancellationToken);

    /// <summary>Null means the revision is unknown to the tenant; otherwise disputes oldest first.</summary>
    Task<IReadOnlyList<TenantPublicationDisputeModel>?> ListAsync(
        Guid tenantId, Guid revisionId, CancellationToken cancellationToken);
}

public sealed record TenantPublicationDisputeModel(
    Guid Id, Guid RevisionId, Guid ClientKey, long DecisionVersion, string OpenedBy, string Reason, DateTime OpenedAtUtc,
    string? ResolvedBy, string? ResolutionNote, DateTime? ResolvedAtUtc)
{
    public string Status => ResolvedAtUtc is null ? "Open" : "Resolved";
}

public enum DisputeOpenOutcome
{
    Created,
    Replayed,
    KeyConflict,
    LimitReached,
    RevisionNotFound,
    DecisionNotFound
}

public sealed record DisputeOpenResult(DisputeOpenOutcome Outcome, TenantPublicationDisputeModel? Dispute);

public enum DisputeResolveOutcome
{
    Resolved,
    NotFound,
    AlreadyResolved,
    ResolverIsOpener
}

public sealed record DisputeResolveResult(DisputeResolveOutcome Outcome, TenantPublicationDisputeModel? Dispute);

public static class TenantPublicationDisputeRules
{
    public const int MaxPerRevision = 100;
}
