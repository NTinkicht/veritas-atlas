using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Infrastructure.Services;

/// <summary>PostgreSQL public-reader projection (VER-P0-16 slice 6, #200). Fail closed on any unreadable fact.</summary>
public sealed class EfPublicPublicationReader : IPublicPublicationReader
{
    private const int MaxCitations = 50;
    private static readonly JsonSerializerOptions CitationOptions = new(JsonSerializerDefaults.Web);
    private readonly VeritasAtlasDbContext _db;
    private readonly TimeProvider _time;
    private readonly IPublicationEvidenceRevalidator _evidence;

    public EfPublicPublicationReader(VeritasAtlasDbContext db, TimeProvider time, IPublicationEvidenceRevalidator evidence)
    {
        _db = db;
        _time = time;
        _evidence = evidence;
    }

    public async Task<PublicPublicationView?> GetAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        // Ids are unique per tenant only; more than one match is ambiguous and therefore hidden.
        var rows = await _db.TenantPublicationRevisions.AsNoTracking()
            .Where(x => x.Id == revisionId).Take(2).ToListAsync(cancellationToken);
        if (rows.Count != 1) return null;
        var row = rows[0];

        if (!Enum.TryParse<LifecycleState>(row.State, ignoreCase: false, out var state)) return null;
        // Only a Published revision can ever be visible (PublicReaderGate); skip evidence work for anything else.
        if (state != LifecycleState.Published) return null;
        var currency = Enum.TryParse<EvidenceCurrency>(row.EvidenceCurrency, ignoreCase: false, out var parsed)
            ? parsed : EvidenceCurrency.Unknown;

        // #511: the bound evidence is revalidated on every serve. Any invalid reference hides the revision. For a
        // freshness-required revision the server-derived currency replaces the publisher-supplied fact, so it is visible only
        // when bound evidence exists and is all current now. A revision without freshness requirement and with bound evidence
        // is labelled from that evidence (historical evidence still needs the historical label). #517: one without bound
        // evidence keeps the audited stored fact only when it is non-current; a stored Current is never served as "current"
        // because no server check derived it, so it is treated as Unknown (visible only as historical with its label).
        var standing = await _evidence.RevalidateAsync(row.TenantId, row.Id, cancellationToken);
        if (standing == PublicationEvidenceStanding.Invalid) return null;
        if (row.FreshnessRequired)
        {
            currency = standing == PublicationEvidenceStanding.Current ? EvidenceCurrency.Current : EvidenceCurrency.Unknown;
        }
        else if (standing != PublicationEvidenceStanding.NoEvidence)
        {
            currency = standing == PublicationEvidenceStanding.Current ? EvidenceCurrency.Current : EvidenceCurrency.NonCurrent;
        }
        else if (currency == EvidenceCurrency.Current)
        {
            currency = EvidenceCurrency.Unknown;
        }
        DateTimeOffset? expires = row.ExpiresAtUtc is { } e ? new DateTimeOffset(DateTime.SpecifyKind(e, DateTimeKind.Utc)) : null;

        var decision = PublicReaderGate.Evaluate(new PublicReaderFacts(
            state, row.PolicyPermitsPublicDisplay, row.Restricted, row.Superseded, expires, _time.GetUtcNow(),
            row.FreshnessRequired, currency, row.HistoricalLabelPresent));
        if (!decision.Visible) return null;

        List<PublicCitationProjection> citations;
        try
        {
            citations = string.IsNullOrEmpty(row.PublicCitationsJson)
                ? []
                : JsonSerializer.Deserialize<List<PublicCitationProjection>>(row.PublicCitationsJson, CitationOptions) ?? [];
        }
        catch (JsonException)
        {
            return null;
        }

        if (citations.Count > MaxCitations || citations.Any(c => c is null || c.CitationLabel is null || c.Title is null || c.Quote is null || c.SourceName is null || c.FreshnessLabel is null || (c.SourceUri is not null && !PublicVisibilityRules.IsPublicSourceUri(c.SourceUri)) || (c.Certainty is not null && !PublicVisibilityRules.IsPublicConfidence(c.Certainty)))) return null;
        var label = currency == EvidenceCurrency.Current ? "current" : "historical";
        return new PublicPublicationView(row.Id, label, citations);
    }
}
