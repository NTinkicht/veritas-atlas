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

        // Tenant and state are bound parameters; the jsonb path only tests whether a citation carries a disclosure string.
        var disclosing = (await _db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM tenant_publication_revisions
            WHERE tenant_id = {tenantId} AND state = {published}
              AND public_citations IS NOT NULL
              AND jsonb_path_exists(public_citations, '$[*] ? (@.contradictionDisclosure.type() == "string")')
            """).ToListAsync(cancellationToken)).Single();

        // Review queue (slice 7): Submitted revisions nobody is assigned to, and disputes still Open. Both are tenant-bound.
        var submitted = nameof(LifecycleState.Submitted);
        var unassigned = await _db.TenantPublicationRevisions.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.State == submitted
                && !_db.TenantPublicationReviewerAssignments.Any(a => a.TenantId == x.TenantId && a.RevisionId == x.Id),
                cancellationToken);
        var openDisputes = await _db.TenantPublicationDisputes.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.ResolvedAtUtc == null, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new TenantPublicationQualitySummary(
            asOfUtc, byState.Values.Sum(), byState, attention, notCurrent, superseded, expired, disclosing,
            unassigned, openDisputes);
    }

    // Stored (wire) spellings of FetchFailureClass, as written by EfTenantFetchAttemptLedger.
    private static readonly string[] FailureClassWireNames =
        ["network", "timeout", "http_status", "size_limit", "policy_denied"];

    /// <summary>Trailing window, in days, of the retrieval reliability counts.</summary>
    public const int ReliabilityWindowDays = 30;

    public async Task<TenantRetrievalReliabilitySummary> GetRetrievalReliabilityAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));

        var windowStart = asOfUtc.AddDays(-ReliabilityWindowDays);
        var succeededName = "succeeded";
        var failedName = "failed";

        // One repeatable-read snapshot so total, succeeded, failed and the per-class split always agree.
        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        var grouped = await _db.TenantFetchAttempts.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.AttemptedAtUtc > windowStart && x.AttemptedAtUtc <= asOfUtc)
            .GroupBy(x => new { x.Outcome, x.FailureClass })
            .Select(g => new { g.Key.Outcome, g.Key.FailureClass, Count = g.Count() })
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var succeeded = grouped.Where(g => g.Outcome == succeededName).Sum(g => g.Count);
        var failedRows = grouped.Where(g => g.Outcome == failedName).ToList();
        var byClass = FailureClassWireNames.ToDictionary(
            name => name, name => failedRows.Where(g => g.FailureClass == name).Sum(g => g.Count));

        return new TenantRetrievalReliabilitySummary(
            asOfUtc, windowStart, succeeded + failedRows.Sum(g => g.Count), succeeded, failedRows.Sum(g => g.Count), byClass);
    }

    // Stored (wire) spellings of ParseFailureClass, as written by EfTenantParseRunLedger.
    private static readonly string[] ParseFailureClassWireNames =
        ["unsupported_format", "malformed", "oversized", "parser_error"];

    public async Task<TenantParseReliabilitySummary> GetParseReliabilityAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));

        var windowStart = asOfUtc.AddDays(-ReliabilityWindowDays);
        var parsedName = "parsed_unverified";
        var failedName = "failed";

        // One repeatable-read snapshot so total, parsed, failed and the per-class split always agree.
        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        var grouped = await _db.TenantParseRuns.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.StartedAtUtc > windowStart && x.StartedAtUtc <= asOfUtc)
            .GroupBy(x => new { x.Outcome, x.FailureClass })
            .Select(g => new { g.Key.Outcome, g.Key.FailureClass, Count = g.Count() })
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var parsed = grouped.Where(g => g.Outcome == parsedName).Sum(g => g.Count);
        var failedRows = grouped.Where(g => g.Outcome == failedName).ToList();
        var byClass = ParseFailureClassWireNames.ToDictionary(
            name => name, name => failedRows.Where(g => g.FailureClass == name).Sum(g => g.Count));

        return new TenantParseReliabilitySummary(
            asOfUtc, windowStart, parsed + failedRows.Sum(g => g.Count), parsed, failedRows.Sum(g => g.Count), byClass);
    }

    public async Task<TenantCoverageSummary> GetCoverageAsync(
        Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));

        // One repeatable-read snapshot so the three counts always agree with each other.
        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        var total = await _db.TenantInvestigations.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId, cancellationToken);
        var withEvidence = await _db.TenantInvestigations.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId
                && _db.TenantInvestigationEvidenceItems.Any(i => i.TenantId == x.TenantId && i.InvestigationId == x.Id),
                cancellationToken);
        var items = await _db.TenantInvestigationEvidenceItems.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId
                && _db.TenantInvestigations.Any(v => v.TenantId == x.TenantId && v.Id == x.InvestigationId),
                cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new TenantCoverageSummary(asOfUtc, total, withEvidence, total - withEvidence, items);
    }
}
