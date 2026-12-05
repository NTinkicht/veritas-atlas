using System.Data;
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

    private const int CandidatePageSize = 50;

    private readonly VeritasAtlasDbContext _db;

    public EfTenantSourceRevisionChangeStore(VeritasAtlasDbContext db)
    {
        _db = db;
    }

    public Task<IReadOnlyList<ChangedSourceRevision>> ListChangedAsync(
        Guid tenantId, int maxSources, CancellationToken cancellationToken) =>
        ListChangedAfterAsync(tenantId, Guid.Empty, maxSources, cancellationToken);

    private async Task<IReadOnlyList<ChangedSourceRevision>> ListChangedAfterAsync(
        Guid tenantId, Guid afterSourceId, int maxSources, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSources, 1);

        // Bounded memory: the database narrows to sources that ever held more than one distinct digest (only those can be
        // Changed), streaming just their ids; each candidate then loads at most MaxRowsPerSource metadata rows, and the scan
        // stops once maxSources changes are found. Old history of unchanged sources is never materialized.
        var changed = new List<ChangedSourceRevision>();
        var lastId = afterSourceId;
        while (true)
        {
            var page = await _db.TenantRawRetrievals.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.SourceEntryId > lastId)
                .GroupBy(x => x.SourceEntryId)
                .Where(g => g.Select(x => x.ContentSha256).Distinct().Count() > 1)
                .Select(g => g.Key)
                .OrderBy(k => k)
                .Take(CandidatePageSize)
                .ToListAsync(cancellationToken);
            if (page.Count == 0) break;
            lastId = page[^1];
            foreach (var sourceId in page)
            {
            var newestFirst = (await _db.TenantRawRetrievals.AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.SourceEntryId == sourceId)
                    .OrderByDescending(x => x.RetrievedAtUtc).ThenBy(x => x.Id)
                    .Take(MaxRowsPerSource)
                    .Select(x => new { x.Id, x.SourceEntryId, x.ContentSha256, x.RetrievedAtUtc })
                    .ToListAsync(cancellationToken))
                .Select(r => new TenantRawRetrievalModel(
                    r.Id, r.SourceEntryId, string.Empty, string.Empty, r.ContentSha256, 0,
                    DateTime.SpecifyKind(r.RetrievedAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(r.RetrievedAtUtc, DateTimeKind.Utc)))
                .ToList();
            var change = SourceRevisionChangeDetector.Detect(newestFirst);
            if (change.Status != SourceRevisionStatus.Changed) continue;
            changed.Add(new ChangedSourceRevision(
                sourceId, change.LatestRetrievalId!.Value, change.LatestSha256!,
                change.PreviousRetrievalId!.Value, change.PreviousSha256!, change.DigestTransitions));
            if (changed.Count == maxSources) return changed;
            }
        }

        return changed;
    }

    public async Task<IReadOnlyList<AffectedEvidenceItem>> ListAffectedEvidenceAsync(
        Guid tenantId, int maxChangedSources, int maxItems, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChangedSources, 1);

        // One repeatable-read snapshot for the changed-source scan and every evidence read, so a retrieval stored
        // concurrently can never make a retrieval look superseded that was latest at the time of the scan. Read-only,
        // so it takes no row locks; any failure propagates (fail closed).
        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        // The source ceiling is a page size, not a result limit: later sources are paged through until maxItems
        // evidence rows are found or the changed sources are exhausted.
        var result = new List<AffectedEvidenceItem>();
        var after = Guid.Empty;
        while (result.Count < maxItems)
        {
            var changed = await ListChangedAfterAsync(tenantId, after, maxChangedSources, cancellationToken);
            if (changed.Count == 0) break;
            after = changed[^1].SourceId;

            var sourceIds = changed.Select(c => c.SourceId).ToList();
            var latestBySource = changed.ToDictionary(c => c.SourceId, c => c.LatestRetrievalId);
            var latestIds = changed.Select(c => c.LatestRetrievalId).ToList();

            // Every join leg is pinned to the caller tenant; only ids are selected.
            var rows = await (
                    from item in _db.TenantInvestigationEvidenceItems.AsNoTracking()
                    join v in _db.TenantEvidenceVerifications.AsNoTracking()
                        on new { item.TenantId, Id = item.EvidenceVerificationId } equals new { v.TenantId, v.Id }
                    join r in _db.TenantRawRetrievals.AsNoTracking()
                        on new { v.TenantId, Id = v.RawRetrievalId } equals new { r.TenantId, r.Id }
                    where item.TenantId == tenantId
                          && sourceIds.Contains(r.SourceEntryId)
                          && !latestIds.Contains(r.Id)
                    orderby r.SourceEntryId, item.InvestigationId, item.Id
                    select new { item.InvestigationId, ItemId = item.Id, SourceId = r.SourceEntryId, BasisId = r.Id })
                .Take(maxItems - result.Count)
                .ToListAsync(cancellationToken);

            result.AddRange(rows.Select(x => new AffectedEvidenceItem(
                x.InvestigationId, x.ItemId, x.SourceId, x.BasisId, latestBySource[x.SourceId])));
            if (changed.Count < maxChangedSources) break;
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
