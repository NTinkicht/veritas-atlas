using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed evidence references of a publication revision (VER-P0-16 gap 1, slice 1, #509). The revision and the
/// evidence reference are both resolved inside the caller tenant, appends run under a per-(tenant, revision) advisory lock
/// so the cap and idempotency are race-free, and each new reference writes an audit event (without the reference text) in
/// the same transaction. The schema independently enforces the same-tenant, Draft-only and append-only rules.
/// </summary>
public sealed class EfTenantPublicationEvidenceStore : ITenantPublicationEvidenceStore
{
    public const string AddedAction = "publication.evidence_reference_added";
    private static readonly Regex Ref = new(@"\Aev1:[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private readonly VeritasAtlasDbContext _db;
    private readonly TimeProvider _timeProvider;

    public EfTenantPublicationEvidenceStore(VeritasAtlasDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<PublicationEvidenceAddResult> AddAsync(
        Guid tenantId, Guid revisionId, PublicationEvidenceReferenceInput input, string actor, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (!Ref.IsMatch(input.EvidenceRef)) throw new ArgumentException("A well-formed ev1 reference is required.", nameof(input));
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > TenantAuditEventLimits.MaxSubjectLength || actor.Any(char.IsControl))
        {
            throw new ArgumentException("A valid actor subject is required.", nameof(actor));
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"publication_evidence:{tenantId:D}:{revisionId:D}";
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
        // Share-lock the revision row before reading its state: a concurrent Submit (which updates the row) then waits for
        // this transaction, so the Draft check below cannot go stale before the guard trigger runs at insert time.
        var state = (await _db.Database.SqlQuery<string>(
            $"SELECT state AS \"Value\" FROM tenant_publication_revisions WHERE tenant_id = {tenantId} AND id = {revisionId} FOR SHARE")
            .ToListAsync(cancellationToken)).SingleOrDefault();
        if (state is null) return new(PublicationEvidenceAddOutcome.NotFound, null);

        var existing = await _db.TenantPublicationRevisionEvidence.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.RevisionId == revisionId && x.EvidenceRef == input.EvidenceRef, cancellationToken);
        if (existing is not null)
        {
            return SamePolicy(existing, input)
                ? new(PublicationEvidenceAddOutcome.Replayed, ToModel(existing))
                : new(PublicationEvidenceAddOutcome.PolicyConflict, null);
        }

        if (state != nameof(LifecycleState.Draft)) return new(PublicationEvidenceAddOutcome.NotDraft, null);
        if (!await _db.TenantEvidenceVerifications.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.ParentEvidenceRef == input.EvidenceRef, cancellationToken))
        {
            return new(PublicationEvidenceAddOutcome.EvidenceNotFound, null);
        }

        var count = await _db.TenantPublicationRevisionEvidence.CountAsync(
            x => x.TenantId == tenantId && x.RevisionId == revisionId, cancellationToken);
        if (count >= PublicationEvidenceLimits.MaxPerRevision) return new(PublicationEvidenceAddOutcome.LimitReached, null);

        // PostgreSQL stores microseconds: keep a returned result identical to a later read.
        var ticks = _timeProvider.GetUtcNow().UtcDateTime.Ticks;
        var now = new DateTime(ticks - ticks % 10, DateTimeKind.Utc);
        var row = new TenantPublicationRevisionEvidence
        {
            TenantId = tenantId, RevisionId = revisionId, EvidenceRef = input.EvidenceRef,
            FreshnessRequired = input.FreshnessRequired, HistoricalEvidenceAllowed = input.HistoricalEvidenceAllowed,
            HistoricalTimeContextPreserved = input.HistoricalTimeContextPreserved, AddedBySubject = actor, CreatedAtUtc = now
        };
        _db.TenantPublicationRevisionEvidence.Add(row);
        var auditId = Guid.NewGuid();
        _db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            Id = auditId,
            EventKey = $"{AddedAction}:{auditId:D}",
            Action = AddedAction,
            EntityType = EfTenantPublicationReviewerAssignmentStore.AuditEntityType,
            EntityId = revisionId.ToString("D"),
            ActorSubject = actor,
            OccurredAtUtc = now
        });
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(PublicationEvidenceAddOutcome.Added, ToModel(row));
    }

    public async Task<IReadOnlyList<PublicationEvidenceReferenceModel>?> ListAsync(
        Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        if (!await _db.TenantPublicationRevisions.AsNoTracking().AnyAsync(
                x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken))
        {
            return null;
        }

        var rows = await _db.TenantPublicationRevisionEvidence.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.EvidenceRef)
            .Take(PublicationEvidenceLimits.MaxPerRevision).ToListAsync(cancellationToken);
        return rows.Select(ToModel).ToList();
    }

    private static bool SamePolicy(TenantPublicationRevisionEvidence row, PublicationEvidenceReferenceInput input) =>
        row.FreshnessRequired == input.FreshnessRequired && row.HistoricalEvidenceAllowed == input.HistoricalEvidenceAllowed
        && row.HistoricalTimeContextPreserved == input.HistoricalTimeContextPreserved;

    private static PublicationEvidenceReferenceModel ToModel(TenantPublicationRevisionEvidence row) =>
        new(row.EvidenceRef, row.FreshnessRequired, row.HistoricalEvidenceAllowed, row.HistoricalTimeContextPreserved,
            row.AddedBySubject, DateTime.SpecifyKind(row.CreatedAtUtc, DateTimeKind.Utc));
}
