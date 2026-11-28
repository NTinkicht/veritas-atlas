using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed quality summary (VER-P1-06 slice 1). Every query is filtered by the caller tenant first, so
/// another tenant's revisions can never contribute to a count.
/// </summary>
public sealed class EfTenantQualitySummaryStore : ITenantQualitySummaryStore
{
    private readonly VeritasAtlasDbContext _db;

    public EfTenantQualitySummaryStore(VeritasAtlasDbContext db)
    {
        _db = db;
    }

    public async Task<TenantPublicationQualitySummary> GetPublicationSummaryAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));

        var published = nameof(LifecycleState.Published);
        var counts = await _db.TenantPublicationRevisions.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .GroupBy(x => x.State)
            .Select(g => new { State = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byState = Enum.GetNames<LifecycleState>().ToDictionary(
            name => name, name => counts.Where(c => c.State == name).Sum(c => c.Count));

        var live = _db.TenantPublicationRevisions.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.State == published);
        var notCurrent = await live.CountAsync(x => x.EvidenceCurrency != "Current", cancellationToken);
        var superseded = await live.CountAsync(x => x.Superseded, cancellationToken);
        var expired = await live.CountAsync(x => x.ExpiresAtUtc != null && x.ExpiresAtUtc <= asOfUtc, cancellationToken);
        var attention = await live.CountAsync(
            x => x.EvidenceCurrency != "Current" || x.Superseded || (x.ExpiresAtUtc != null && x.ExpiresAtUtc <= asOfUtc),
            cancellationToken);

        return new TenantPublicationQualitySummary(
            asOfUtc, byState.Values.Sum(), byState, attention, notCurrent, superseded, expired);
    }
}
