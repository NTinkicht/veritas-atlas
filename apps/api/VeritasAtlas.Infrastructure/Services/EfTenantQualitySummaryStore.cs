using System.Data;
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

        // All five aggregates must come from ONE snapshot: publishers change revisions concurrently, and separate
        // READ COMMITTED statements could otherwise disagree (e.g. attention=1 while byState.Published=0). A
        // repeatable-read transaction pins a single MVCC snapshot at its first query; it is read-only, so it takes no
        // row locks and never blocks writers. Any failure propagates (fail closed) and the transaction rolls back.
        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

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

        await transaction.CommitAsync(cancellationToken);

        return new TenantPublicationQualitySummary(
            asOfUtc, byState.Values.Sum(), byState, attention, notCurrent, superseded, expired);
    }
}
