using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Parsing;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>
/// VER-P1-06 slice 9. Claims are never stored, so the tenant's claims are the <c>claim-extraction/v1</c> candidates
/// of its verified evidence. Evidence is ordered newest verification first (id as tie-break) and each evidence
/// item's claims follow in extractor order; the first <see cref="DefaultWindow"/> claims are the window. A claim is
/// unsupported when <see cref="IClaimEvidenceValidationService"/> rejects its evidence under the current-only policy
/// at the server clock. Evidence whose stored chunks fail extraction integrity yields no claims. Read-only; the
/// tenant filter is applied to every query.
/// </summary>
public sealed class EfUnsupportedClaimRateService : IUnsupportedClaimRateService
{
    public const int DefaultWindow = 500;
    private const int DefaultPageSize = 500;

    private readonly VeritasAtlasDbContext _db;
    private readonly IClaimExtractor _extractor;
    private readonly IClaimEvidenceValidationService _validator;
    private readonly int _window;
    private readonly int _pageSize;

    public EfUnsupportedClaimRateService(
        VeritasAtlasDbContext db, IClaimExtractor extractor, IClaimEvidenceValidationService validator, int window = DefaultWindow,
        int pageSize = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(window, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        _pageSize = pageSize;
        _db = db;
        _extractor = extractor;
        _validator = validator;
        _window = window;
    }

    public async Task<TenantUnsupportedClaimSummary> GetAsync(Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant is required.", nameof(tenantId));

        var ordered = (
            from v in _db.TenantEvidenceVerifications.AsNoTracking()
            join p in _db.TenantParseRuns.AsNoTracking()
                on new { v.TenantId, Id = v.ParseRunId } equals new { p.TenantId, p.Id }
            where v.TenantId == tenantId
            orderby v.CreatedAtUtc descending, v.Id
            select new { v.ParentEvidenceRef, v.ParseRunId, p.ParserName, p.ParserVersion });

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int evaluated = 0, unsupported = 0;
        // Page through every verification (newest first) until the window is full or the evidence is exhausted.
        for (var skip = 0; evaluated < _window; skip += _pageSize)
        {
        var page = await ordered.Skip(skip).Take(_pageSize).ToListAsync(cancellationToken);
        if (page.Count == 0) break;
        foreach (var verification in page)
        {
            if (evaluated >= _window) break;
            // The newest verification of a reference is authoritative (same rule as search and freshness).
            if (!seen.Add(verification.ParentEvidenceRef)) continue;

            var chunks = (await _db.TenantEvidenceChunks.AsNoTracking()
                .Where(c => c.TenantId == tenantId && c.ParseRunId == verification.ParseRunId
                    && c.ParentEvidenceRef == verification.ParentEvidenceRef)
                .OrderBy(c => c.Ordinal)
                .ToListAsync(cancellationToken))
                .Select(c => new EvidenceChunk(c.ParentEvidenceRef, c.Ordinal, c.ElementId, c.Text, c.TextSha256))
                .ToList();
            if (chunks.Count == 0) continue;
            var extracted = _extractor.Extract(tenantId, chunks);
            if (!extracted.Succeeded || extracted.Claims.Count == 0) continue;

            var taken = Math.Min(_window - evaluated, extracted.Claims.Count);
            var result = await _validator.ValidateAsync(
                tenantId,
                new ClaimEvidenceValidationRequest(
                    true, SourceFreshnessClaimPolicy.CurrentOnly,
                    [new ClaimEvidenceCitation(verification.ParentEvidenceRef, verification.ParserName, verification.ParserVersion, null)]),
                cancellationToken);
            // An invalid request is rejected evidence: fail closed as unsupported.
            if (!(result.Outcome == ClaimEvidenceValidationOutcome.Validated && result.Valid)) unsupported += taken;
            evaluated += taken;
        }
        }

        return new TenantUnsupportedClaimSummary(asOfUtc, unsupported, evaluated, _window);
    }
}
