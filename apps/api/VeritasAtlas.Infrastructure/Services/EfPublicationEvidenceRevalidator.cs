using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// VER-P0-16 gap 1, slice 2 (#511): validates each evidence reference bound to a publication revision with the claim-level
/// policy recorded when it was bound. Any failure, an over-limit set, or a freshness-required reference that is not current
/// makes the whole revision <see cref="PublicationEvidenceStanding.Invalid"/>. The bound reference pins no parser identity
/// (#509 schema), so the parser of the reference's own verified parse run is cited; every other citation-integrity check
/// (tenant scope, authenticated provenance, raw digest, freshness on the server clock) applies unchanged.
/// </summary>
public sealed class EfPublicationEvidenceRevalidator : IPublicationEvidenceRevalidator
{
    private readonly VeritasAtlasDbContext _db;
    private readonly IClaimEvidenceValidationService _validator;

    public EfPublicationEvidenceRevalidator(VeritasAtlasDbContext db, IClaimEvidenceValidationService validator)
    {
        _db = db;
        _validator = validator;
    }

    public async Task<PublicationEvidenceStanding> RevalidateAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));
        var refs = await _db.TenantPublicationRevisionEvidence.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revisionId)
            .OrderBy(x => x.EvidenceRef)
            .Take(PublicationEvidenceLimits.MaxPerRevision + 1).ToListAsync(cancellationToken);
        if (refs.Count == 0) return PublicationEvidenceStanding.NoEvidence;
        if (refs.Count > PublicationEvidenceLimits.MaxPerRevision) return PublicationEvidenceStanding.Invalid;

        var historical = false;
        foreach (var bound in refs)
        {
            // Same candidate rule as the validation service: the most recently retrieved verified retrieval in this tenant.
            var parser = await (
                from v in _db.TenantEvidenceVerifications.AsNoTracking()
                join r in _db.TenantRawRetrievals.AsNoTracking()
                    on new { v.TenantId, Id = v.RawRetrievalId } equals new { r.TenantId, r.Id }
                join p in _db.TenantParseRuns.AsNoTracking()
                    on new { v.TenantId, Id = v.ParseRunId } equals new { p.TenantId, p.Id }
                where v.TenantId == tenantId && v.ParentEvidenceRef == bound.EvidenceRef
                orderby r.RetrievedAtUtc descending, r.Id
                select new { p.ParserName, p.ParserVersion }).Take(1).ToListAsync(cancellationToken);
            if (parser.Count == 0) return PublicationEvidenceStanding.Invalid;

            var policy = new SourceFreshnessClaimPolicy(bound.HistoricalEvidenceAllowed, bound.HistoricalTimeContextPreserved);
            var result = await _validator.ValidateAsync(
                tenantId,
                new ClaimEvidenceValidationRequest(
                    EvidenceRequired: true, policy,
                    [new ClaimEvidenceCitation(bound.EvidenceRef, parser[0].ParserName, parser[0].ParserVersion, null)]),
                cancellationToken);
            if (result.Outcome != ClaimEvidenceValidationOutcome.Validated || !result.Valid || result.Items.Count != 1)
                return PublicationEvidenceStanding.Invalid;

            if (result.Items[0].Freshness != FreshnessState.Current)
            {
                if (bound.FreshnessRequired) return PublicationEvidenceStanding.Invalid;
                historical = true;
            }
        }

        return historical ? PublicationEvidenceStanding.Historical : PublicationEvidenceStanding.Current;
    }
}
