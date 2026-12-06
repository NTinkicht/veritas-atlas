using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>VER-P1-03 slice 1 (#477): read-only candidates for source refresh; never loads raw bytes.</summary>
public sealed class EfRefreshCandidateStore : IRefreshCandidateStore
{
    private readonly VeritasAtlasDbContext _db;

    public EfRefreshCandidateStore(VeritasAtlasDbContext db) => _db = db;

    private IQueryable<Row> Candidates() =>
        _db.TenantSourceRegistryEntries.AsNoTracking().Select(s => new Row
        {
            TenantId = s.TenantId,
            SourceId = s.Id,
            CanonicalKey = s.CanonicalKey,
            LastRetrievedAtUtc = _db.TenantRawRetrievals.Where(r => r.TenantId == s.TenantId && r.SourceEntryId == s.Id)
                .Max(r => (DateTime?)r.RetrievedAtUtc),
            LastFinalUri = _db.TenantRawRetrievals.Where(r => r.TenantId == s.TenantId && r.SourceEntryId == s.Id)
                .OrderByDescending(r => r.RetrievedAtUtc).Select(r => r.FinalUri).FirstOrDefault(),
            LastSuccessAtUtc = _db.TenantFetchAttempts.Where(a => a.TenantId == s.TenantId && a.SourceEntryId == s.Id && a.Outcome == "succeeded")
                .Max(a => (DateTime?)a.AttemptedAtUtc),
            LastFailureAtUtc = _db.TenantFetchAttempts.Where(a => a.TenantId == s.TenantId && a.SourceEntryId == s.Id && a.Outcome == "failed")
                .Max(a => (DateTime?)a.AttemptedAtUtc),
            ConsecutiveFailures = _db.TenantFetchAttempts.Count(a => a.TenantId == s.TenantId && a.SourceEntryId == s.Id && a.Outcome == "failed"
                && (_db.TenantFetchAttempts.Where(o => o.TenantId == s.TenantId && o.SourceEntryId == s.Id && o.Outcome == "succeeded")
                        .Max(o => (DateTime?)o.AttemptedAtUtc) == null
                    || a.AttemptedAtUtc > _db.TenantFetchAttempts.Where(o => o.TenantId == s.TenantId && o.SourceEntryId == s.Id && o.Outcome == "succeeded")
                        .Max(o => (DateTime?)o.AttemptedAtUtc))),
            LastFailureHttpStatus = _db.TenantFetchAttempts.Where(a => a.TenantId == s.TenantId && a.SourceEntryId == s.Id && a.Outcome == "failed")
                .OrderByDescending(a => a.AttemptedAtUtc).Select(a => a.HttpStatus).FirstOrDefault(),
            LastFailureClass = _db.TenantFetchAttempts.Where(a => a.TenantId == s.TenantId && a.SourceEntryId == s.Id && a.Outcome == "failed")
                .OrderByDescending(a => a.AttemptedAtUtc).Select(a => a.FailureClass).FirstOrDefault(),
            PolicyVersion = _db.TenantSourceFetchPolicies.Where(p => p.TenantId == s.TenantId && p.SourceRegistryEntryId == s.Id)
                .OrderByDescending(p => p.Revision).Select(p => p.PolicyVersion).FirstOrDefault(),
            Jurisdiction = _db.TenantSourceFetchPolicies.Where(p => p.TenantId == s.TenantId && p.SourceRegistryEntryId == s.Id)
                .OrderByDescending(p => p.Revision).Select(p => p.Jurisdiction).FirstOrDefault(),
            SourceType = _db.TenantSourceFetchPolicies.Where(p => p.TenantId == s.TenantId && p.SourceRegistryEntryId == s.Id)
                .OrderByDescending(p => p.Revision).Select(p => p.SourceType).FirstOrDefault(),
        });

    private sealed class Row
    {
        public Guid TenantId { get; set; }
        public Guid SourceId { get; set; }
        public string CanonicalKey { get; set; } = string.Empty;
        public DateTime? LastRetrievedAtUtc { get; set; }
        public string? LastFinalUri { get; set; }
        public string? PolicyVersion { get; set; }
        public string? Jurisdiction { get; set; }
        public string? SourceType { get; set; }
        public DateTime? LastSuccessAtUtc { get; set; }
        public DateTime? LastFailureAtUtc { get; set; }
        public int ConsecutiveFailures { get; set; }
        public int? LastFailureHttpStatus { get; set; }
        public string? LastFailureClass { get; set; }

        public RefreshCandidate ToModel() => new(
            TenantId, SourceId, CanonicalKey, LastRetrievedAtUtc, LastFinalUri, PolicyVersion, Jurisdiction, SourceType,
            LastSuccessAtUtc, LastFailureAtUtc, ConsecutiveFailures, LastFailureHttpStatus, LastFailureClass);
    }

    public async Task<IReadOnlyList<RefreshCandidate>> ListWithPolicyAsync(int limit, CancellationToken cancellationToken) =>
        (await Candidates()
            .Where(c => c.PolicyVersion != null
                && (EF.Functions.ILike(c.CanonicalKey, "https://%") || EF.Functions.ILike(c.CanonicalKey, "http://%")))
            // Never-attempted first, then least-recently-attempted: a failing never-retrieved source moves
            // behind the others after each attempt, so it cannot monopolise the bounded scan window.
            .OrderBy(c => c.LastRetrievedAtUtc == null && c.LastSuccessAtUtc == null && c.LastFailureAtUtc == null ? 0 : 1)
            .ThenBy(c => EF.Functions.Greatest(c.LastRetrievedAtUtc, c.LastSuccessAtUtc, c.LastFailureAtUtc))
            .ThenBy(c => c.TenantId)
            .ThenBy(c => c.SourceId)
            .Take(Math.Clamp(limit, 1, ScheduledRefreshOptions.MaxCandidatesScanned))
            .ToListAsync(cancellationToken)).Select(r => r.ToModel()).ToList();

    public async Task<RefreshCandidate?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken) =>
        (await Candidates().Where(c => c.TenantId == tenantId && c.SourceId == sourceId)
            .FirstOrDefaultAsync(cancellationToken))?.ToModel();
}
