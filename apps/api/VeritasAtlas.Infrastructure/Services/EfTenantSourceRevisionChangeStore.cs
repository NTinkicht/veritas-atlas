using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed changed-source discovery (VER-P1-03). Every query filters by the caller tenant first and reads
/// metadata columns only (never <c>RawBytes</c>). Status is decided by the same pure
/// <see cref="SourceRevisionChangeDetector"/> that backs the single-source endpoint.
/// </summary>
public sealed class EfTenantSourceRevisionChangeStore : ITenantSourceRevisionChangeStore
{
    /// <summary>Per-source newest rows considered, matching the single-source endpoint ceiling.</summary>
    public const int MaxRowsPerSource = 100;

    private readonly VeritasAtlasDbContext _db;

    public EfTenantSourceRevisionChangeStore(VeritasAtlasDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<ChangedSourceRevision>> ListChangedAsync(
        Guid tenantId, int maxSources, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSources, 1);

        var rows = await _db.TenantRawRetrievals.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => new { x.SourceEntryId, x.Id, x.ContentSha256, x.RetrievedAtUtc })
            .ToListAsync(cancellationToken);

        var changed = new List<ChangedSourceRevision>();
        foreach (var group in rows.GroupBy(r => r.SourceEntryId).OrderBy(g => g.Key))
        {
            var newestFirst = group
                .OrderByDescending(r => r.RetrievedAtUtc).ThenBy(r => r.Id)
                .Take(MaxRowsPerSource)
                .Select(r => new TenantRawRetrievalModel(
                    r.Id, r.SourceEntryId, string.Empty, string.Empty, r.ContentSha256, 0,
                    DateTime.SpecifyKind(r.RetrievedAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(r.RetrievedAtUtc, DateTimeKind.Utc)))
                .ToList();
            var change = SourceRevisionChangeDetector.Detect(newestFirst);
            if (change.Status != SourceRevisionStatus.Changed) continue;
            changed.Add(new ChangedSourceRevision(
                group.Key, change.LatestRetrievalId!.Value, change.LatestSha256!,
                change.PreviousRetrievalId!.Value, change.PreviousSha256!, change.DigestTransitions));
            if (changed.Count == maxSources) break;
        }

        return changed;
    }
}
