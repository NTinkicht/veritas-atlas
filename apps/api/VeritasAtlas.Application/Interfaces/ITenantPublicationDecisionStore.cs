namespace VeritasAtlas.Application.Interfaces;

/// <summary>
/// VER-P1-02: read-only history of the tracked editorial decisions (lifecycle transitions) of a publication
/// revision. It only reads the append-only transition ledger written by the revision store.
/// </summary>
public interface ITenantPublicationDecisionStore
{
    public const int MaxRows = 500;

    /// <summary>Null means the revision is unknown to the tenant; otherwise decisions oldest first.</summary>
    Task<IReadOnlyList<TenantPublicationDecisionModel>?> ListAsync(
        Guid tenantId, Guid revisionId, CancellationToken cancellationToken);
}

public sealed record TenantPublicationDecisionModel(
    long Version, string Action, string FromState, string ToState, string Actor, string ActorRole, DateTime OccurredAtUtc);
