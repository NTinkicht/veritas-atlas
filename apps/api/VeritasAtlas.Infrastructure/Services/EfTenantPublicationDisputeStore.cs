using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed dispute tracking for the editorial decisions of a publication revision (VER-P1-02
/// slice 4). The revision is resolved inside the caller tenant first, so another tenant's ids answer like
/// unknown ones. Open and resolve take the same per-(tenant, revision) advisory lock, so the cap, the
/// idempotency key and the single resolution are race-free; each change writes an audit event (without the
/// text) in the same transaction.
/// </summary>
public sealed class EfTenantPublicationDisputeStore : ITenantPublicationDisputeStore
{
    public const string OpenedAction = "publication.dispute_opened";
    public const string ResolvedAction = "publication.dispute_resolved";
    private readonly VeritasAtlasDbContext _db;
    private readonly TimeProvider _timeProvider;

    public EfTenantPublicationDisputeStore(VeritasAtlasDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<DisputeOpenResult> OpenAsync(
        Guid tenantId, Guid revisionId, Guid clientKey, long decisionVersion, string reason, string opener,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (clientKey == Guid.Empty) throw new ArgumentException("A client key is required.", nameof(clientKey));
        if (decisionVersion <= 0) throw new ArgumentOutOfRangeException(nameof(decisionVersion));
        if (TenantPublicationCommentRules.NormalizeBody(reason) != reason)
        {
            throw new ArgumentException("A normalized reason is required.", nameof(reason));
        }

        RequireSubject(opener, nameof(opener));
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(tenantId, revisionId, cancellationToken);
        if (!await _db.TenantPublicationRevisions.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken))
        {
            return new DisputeOpenResult(DisputeOpenOutcome.RevisionNotFound, null);
        }

        var existing = await _db.TenantPublicationDisputes.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.RevisionId == revisionId && x.ClientKey == clientKey, cancellationToken);
        if (existing is not null)
        {
            return existing.Reason == reason && existing.OpenedBySubject == opener && existing.DecisionVersion == decisionVersion
                ? new DisputeOpenResult(DisputeOpenOutcome.Replayed, ToModel(existing))
                : new DisputeOpenResult(DisputeOpenOutcome.KeyConflict, null);
        }

        if (!await _db.TenantPublicationTransitions.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.RevisionId == revisionId && x.Version == decisionVersion, cancellationToken))
        {
            return new DisputeOpenResult(DisputeOpenOutcome.DecisionNotFound, null);
        }

        var count = await _db.TenantPublicationDisputes.CountAsync(
            x => x.TenantId == tenantId && x.RevisionId == revisionId, cancellationToken);
        if (count >= TenantPublicationDisputeRules.MaxPerRevision)
        {
            return new DisputeOpenResult(DisputeOpenOutcome.LimitReached, null);
        }

        var now = Now();
        var row = new TenantPublicationDispute
        {
            TenantId = tenantId, Id = Guid.NewGuid(), RevisionId = revisionId, ClientKey = clientKey,
            DecisionVersion = decisionVersion, OpenedBySubject = opener, Reason = reason, OpenedAtUtc = now
        };
        _db.TenantPublicationDisputes.Add(row);
        AddAudit(tenantId, revisionId, OpenedAction, opener, now);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DisputeOpenResult(DisputeOpenOutcome.Created, ToModel(row));
    }

    public async Task<DisputeResolveResult> ResolveAsync(
        Guid tenantId, Guid revisionId, Guid disputeId, string note, string resolver, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (TenantPublicationCommentRules.NormalizeBody(note) != note)
        {
            throw new ArgumentException("A normalized resolution note is required.", nameof(note));
        }

        RequireSubject(resolver, nameof(resolver));
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(tenantId, revisionId, cancellationToken);
        var row = await _db.TenantPublicationDisputes.SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.RevisionId == revisionId && x.Id == disputeId, cancellationToken);
        if (row is null) return new DisputeResolveResult(DisputeResolveOutcome.NotFound, null);
        if (row.ResolvedAtUtc is not null) return new DisputeResolveResult(DisputeResolveOutcome.AlreadyResolved, null);
        if (row.OpenedBySubject == resolver) return new DisputeResolveResult(DisputeResolveOutcome.ResolverIsOpener, null);

        var now = Now();
        row.ResolvedBySubject = resolver;
        row.ResolutionNote = note;
        row.ResolvedAtUtc = now;
        AddAudit(tenantId, revisionId, ResolvedAction, resolver, now);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DisputeResolveResult(DisputeResolveOutcome.Resolved, ToModel(row));
    }

    public async Task<IReadOnlyList<TenantPublicationDisputeModel>?> ListAsync(
        Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (!await _db.TenantPublicationRevisions.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken))
        {
            return null;
        }

        var rows = await _db.TenantPublicationDisputes.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.OpenedAtUtc).ThenBy(x => x.Id)
            .Take(TenantPublicationDisputeRules.MaxPerRevision)
            .ToListAsync(cancellationToken);
        return rows.Select(ToModel).ToList();
    }

    private Task<int> LockAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        var lockKey = $"publication_disputes:{tenantId:D}:{revisionId:D}";
        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
    }

    private static void RequireSubject(string subject, string name)
    {
        if (TenantPublicationReviewerRules.Normalize(subject) != subject || subject.Length > TenantAuditEventLimits.MaxSubjectLength)
        {
            throw new ArgumentException("A valid subject is required.", name);
        }
    }

    // PostgreSQL stores microseconds: keep a returned result identical to a later read.
    private DateTime Now()
    {
        var ticks = _timeProvider.GetUtcNow().UtcDateTime.Ticks;
        return new DateTime(ticks - ticks % 10, DateTimeKind.Utc);
    }

    private void AddAudit(Guid tenantId, Guid revisionId, string action, string actor, DateTime now)
    {
        var auditId = Guid.NewGuid();
        _db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            Id = auditId,
            EventKey = $"{action}:{auditId:D}",
            Action = action,
            EntityType = EfTenantPublicationReviewerAssignmentStore.AuditEntityType,
            EntityId = revisionId.ToString("D"),
            ActorSubject = actor,
            OccurredAtUtc = now
        });
    }

    private static TenantPublicationDisputeModel ToModel(TenantPublicationDispute row) =>
        new(row.Id, row.RevisionId, row.ClientKey, row.DecisionVersion, row.OpenedBySubject, row.Reason,
            DateTime.SpecifyKind(row.OpenedAtUtc, DateTimeKind.Utc), row.ResolvedBySubject, row.ResolutionNote,
            row.ResolvedAtUtc is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null);
}
