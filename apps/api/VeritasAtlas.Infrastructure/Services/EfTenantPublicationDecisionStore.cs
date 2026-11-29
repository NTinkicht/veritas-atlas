using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>PostgreSQL-backed decision history (VER-P1-02). Every query is filtered by the caller tenant first.</summary>
public sealed class EfTenantPublicationDecisionStore : ITenantPublicationDecisionStore
{
    private readonly VeritasAtlasDbContext _db;

    public EfTenantPublicationDecisionStore(VeritasAtlasDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<TenantPublicationDecisionModel>?> ListAsync(
        Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (!await _db.TenantPublicationRevisions.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken))
        {
            return null;
        }

        var rows = await _db.TenantPublicationTransitions.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.Version)
            .Take(ITenantPublicationDecisionStore.MaxRows)
            .ToListAsync(cancellationToken);
        return rows.Select(x => new TenantPublicationDecisionModel(
            x.Version, x.Action, x.FromState, x.ToState, x.ActorId, x.ActorRole,
            DateTime.SpecifyKind(x.OccurredAtUtc, DateTimeKind.Utc))).ToList();
    }
}
