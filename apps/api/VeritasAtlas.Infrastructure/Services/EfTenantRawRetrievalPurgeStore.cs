using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

public sealed class EfTenantRawRetrievalPurgeStore : ITenantRawRetrievalPurgeStore
{
    public const string PurgedAction = "retention.purged";

    private readonly VeritasAtlasDbContext _db;
    private readonly TimeProvider _timeProvider;

    public EfTenantRawRetrievalPurgeStore(VeritasAtlasDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<RawRetrievalPurgeResult> PurgeAsync(
        Guid tenantId, Guid rawRetrievalId, string operationId, string actorSubject, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant id is required.", nameof(tenantId));
        if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 100 || operationId.Any(char.IsControl))
            throw new ArgumentException("A usable operation id is required.", nameof(operationId));
        if (string.IsNullOrWhiteSpace(actorSubject)
            || actorSubject.Length > TenantAuditEventLimits.MaxSubjectLength
            || actorSubject.Any(char.IsControl))
            throw new ArgumentException("A usable actor subject is required.", nameof(actorSubject));

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);

        // Lock the row (without loading up to 16 MiB of bytes) so concurrent purges and retention appends serialise.
        var locked = await _db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tenant_raw_retrievals WHERE tenant_id = {tenantId} AND id = {rawRetrievalId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (locked.Count == 0) return new(RawRetrievalPurgeOutcome.NotFound, null);

        var purgedAt = await _db.TenantRawRetrievals.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == rawRetrievalId)
            .Select(x => x.PurgedAtUtc).SingleAsync(cancellationToken);
        var eventKey = $"{PurgedAction}:{rawRetrievalId:D}:{operationId}";
        if (purgedAt is not null)
        {
            var same = await _db.TenantAuditEvents.AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.EventKey == eventKey, cancellationToken);
            return new(same ? RawRetrievalPurgeOutcome.Replayed : RawRetrievalPurgeOutcome.AlreadyPurged, null);
        }

        var record = await _db.TenantRetentionRecords.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RawRetrievalId == rawRetrievalId)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(cancellationToken);
        var attestations = await _db.TenantRetrievalAttestations.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.RawRetrievalId == rawRetrievalId, cancellationToken);
        var parseRuns = await _db.TenantParseRuns.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.RawRetrievalId == rawRetrievalId, cancellationToken);
        var verifications = await _db.TenantEvidenceVerifications.AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.RawRetrievalId == rawRetrievalId, cancellationToken);

        var now = _timeProvider.GetUtcNow();
        var decision = RetentionDeletionGate.Evaluate(new RetentionRequest(
            RetentionRecordKind.RawRetrieval, tenantId.ToString("D"), tenantId.ToString("D"), operationId,
            RetainUntil: record?.RetainUntilUtc is { } until ? new DateTimeOffset(DateTime.SpecifyKind(until, DateTimeKind.Utc)) : null,
            Now: now, LegalHold: record?.LegalHold ?? false,
            HasLiveReference: parseRuns > 0 || verifications > 0, AuditTrailPresent: attestations > 0));
        if (decision.Outcome != RetentionOutcome.Allow)
            return new(RawRetrievalPurgeOutcome.Denied, decision.DenialCode);

        var at = new DateTime(now.UtcDateTime.Ticks - now.UtcDateTime.Ticks % 10, DateTimeKind.Utc);
        try
        {
            var changed = await _db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE tenant_raw_retrievals SET raw_bytes = NULL, purged_at_utc = {at} WHERE tenant_id = {tenantId} AND id = {rawRetrievalId} AND raw_bytes IS NOT NULL",
                cancellationToken);
            if (changed != 1) return new(RawRetrievalPurgeOutcome.Conflict, null);

            var audit = new TenantAuditEvent
            {
                TenantId = tenantId, Id = Guid.NewGuid(), EventKey = eventKey, Action = PurgedAction,
                EntityType = EfTenantRetentionRecordStore.AuditEntityType, EntityId = rawRetrievalId.ToString("D"),
                ActorSubject = actorSubject, OccurredAtUtc = at
            };
            _db.TenantAuditEvents.Add(audit);
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return new(RawRetrievalPurgeOutcome.Purged, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" or "23514" })
        {
            // The audit event could not be written: the redaction rolls back with it (disposing the transaction).
            foreach (var entry in _db.ChangeTracker.Entries().ToList()) entry.State = EntityState.Detached;
            return new(RawRetrievalPurgeOutcome.Conflict, null);
        }
    }
}
