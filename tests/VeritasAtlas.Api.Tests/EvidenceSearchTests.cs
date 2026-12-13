using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-09 (#159): tenant-scoped search over verified evidence. Database tests run on a real
/// PostgreSQL when <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_evidencesearch</c> database).
/// All fixtures are hand-written and SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EvidenceSearchTests
{
    private const string SigningSecret = "evidence-search-test-only-key-not-for-production-01";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly DateTime At = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
    private const string Uri = "https://www.legislation.gov.uk/synthetic/act/1/data.xml";
    private static readonly SourceFreshnessPolicy Policy =
        new("p1", "v1", "synthetic", true, 3600, "etag", false, "registry");

    private sealed class FixedPolicies(SourceFreshnessPolicy? policy) : ISourceFreshnessPolicyResolver
    {
        public Task<SourceFreshnessPolicyResolution?> ResolveAsync(Guid t, Guid s, CancellationToken ct) =>
            Task.FromResult<SourceFreshnessPolicyResolution?>(policy is null ? null : new(policy, policy));
    }

    private sealed class NoProofRevisions : ISourceRevisionEvidenceProvider
    {
        public Task<SourceRevisionEvidence> GetAsync(Guid t, Guid r, CancellationToken ct) =>
            Task.FromResult(new SourceRevisionEvidence(false, false, false));
    }

    private sealed class EchoVerifier : IPublisherBindingVerifier
    {
        public Task<PublisherBindingVerification> VerifyAsync(AttestationClaim c, CancellationToken ct) =>
            Task.FromResult(new PublisherBindingVerification(
                c.PublisherIdentity, c.BindingMechanism, c.BindingReference, c.FinalUri, c.ContentSha256, true));
    }

    private sealed class MutableTime(DateTime utc) : TimeProvider
    {
        public DateTime Now { get; set; } = utc;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static EvidenceSearchRequest Req(
        string q = "section", Guid? source = null, string? jurisdiction = null, string? type = null,
        FreshnessState? freshness = null, int size = 20, string? cursor = null,
        DateTime? from = null, DateTime? to = null, string? parser = null, string? parserVersion = null,
        string? subject = null) =>
        new(q, source, jurisdiction, type, from, to, freshness, size, cursor, parser, parserVersion, subject);

    private static EfEvidenceSearchService Search(VeritasAtlasDbContext db, MutableTime time, SourceFreshnessPolicy? policy) =>
        new(db, new EfEvidenceFreshnessService(db, new FixedPolicies(policy), new NoProofRevisions(), time));

    [TestMethod]
    public async Task MalformedRequestsAreRefusedBeforeTheDatabaseIsTouched()
    {
        var service = new EfEvidenceSearchService(null!, null!);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.SearchAsync(Guid.Empty, Req(), CancellationToken.None));
        foreach (var bad in new[]
                 {
                     Req(q: " "), Req(q: "a\nb"), Req(q: new string('x', EvidenceSearchLimits.MaxQueryLength + 1)),
                     Req(size: 0), Req(size: EvidenceSearchLimits.MaxPageSize + 1), Req(jurisdiction: "a\u0001"),
                     Req(type: new string('x', EvidenceSearchLimits.MaxFilterLength + 1)),
                     Req(from: At.AddDays(1), to: At), Req(freshness: (FreshnessState)99), Req(cursor: ""),
                     Req(parser: "a\u0001"), Req(parserVersion: new string('x', EvidenceSearchLimits.MaxFilterLength + 1)),
                     Req(subject: " "), Req(subject: "a\u0001"), Req(subject: new string('x', EvidenceSearchLimits.MaxFilterLength + 1)),
                     Req(cursor: new string('A', EvidenceSearchLimits.MaxCursorLength + 1)),
                 })
        {
            var page = await service.SearchAsync(TenantA, bad, CancellationToken.None);
            Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest, page.Outcome);
            Assert.AreEqual(0, page.Hits.Count);
        }
    }

    [TestMethod]
    public async Task OnlyVerifiedEvidenceOfTheCallersTenantIsSearchable()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var verified = await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        await SeedAsync(db, TenantA, "r2", "beta", verify: false);
        var time = new MutableTime(At.AddMinutes(30));

        var page = await Search(db, time, Policy).SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.AreEqual(EvidenceSearchOutcome.Ok, page.Outcome);
        Assert.AreEqual(1, page.Hits.Count, "the parsed-but-unverified record must not appear");
        Assert.AreEqual(verified, page.Hits[0].EvidenceRef);
        Assert.AreEqual(Uri, page.Hits[0].SourceUri);
        Assert.AreEqual("gb-uk", page.Hits[0].Jurisdiction);
        Assert.AreEqual("Authenticated", page.Hits[0].AttestationState, ignoreCase: true);
        Assert.AreEqual(VeritasAtlas.Domain.Parsing.UkLegislationParserV1.Name, page.Hits[0].ParserName);
        Assert.AreEqual(VeritasAtlas.Domain.Parsing.UkLegislationParserV1.Version, page.Hits[0].ParserVersion);
        Assert.IsNull(page.NextCursor);
        Assert.AreEqual("Section alpha.", page.Hits[0].Snippet, "the snippet is the matched verified chunk text");

        var foreign = await Search(db, time, Policy).SearchAsync(TenantB, Req(), CancellationToken.None);
        Assert.AreEqual(0, foreign.Hits.Count, "another tenant sees nothing");
        var noMatch = await Search(db, time, Policy).SearchAsync(TenantA, Req(q: "zzzunmatched"), CancellationToken.None);
        Assert.AreEqual(0, noMatch.Hits.Count);
    }

    [TestMethod]
    public async Task FreshnessIsReEvaluatedOnEveryRequestBeforeTheCurrentFilter()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        var time = new MutableTime(At.AddMinutes(30));
        var service = Search(db, time, Policy);

        var current = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current), CancellationToken.None);
        Assert.AreEqual(1, current.Hits.Count);
        Assert.AreEqual(FreshnessState.Current, current.Hits[0].Freshness);

        time.Now = At.AddHours(3); // same indexed record, now outside the policy window
        var stillCurrent = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current), CancellationToken.None);
        Assert.AreEqual(0, stillCurrent.Hits.Count, "a previously CURRENT record must be re-evaluated, not trusted");
        var unfiltered = await service.SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.AreEqual(FreshnessState.Stale, unfiltered.Hits.Single().Freshness);
        Assert.IsFalse(unfiltered.Hits.Single().FreshnessEligible);

        var noPolicy = await Search(db, time, null).SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.AreEqual(FreshnessState.Unknown, noPolicy.Hits.Single().Freshness, "no policy fails closed to Unknown");
    }

    /// <summary>
    /// VER-P0-08 (#484): through the production search service, a candidate exactly at the policy
    /// max age (3600 s) is still CURRENT, and the same candidate one second later leaves the CURRENT
    /// filter; a next-page cursor issued before the boundary never leaks a now-stale hit.
    /// </summary>
    [TestMethod]
    public async Task MaxAgeIsInclusiveAndOneSecondLaterTheCandidateLeavesCurrentResultsAndLaterPages()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        foreach (var (key, word) in new[] { ("r1", "alpha"), ("r2", "beta"), ("r3", "gamma") })
            await SeedAsync(db, TenantA, key, word, verify: true);
        var time = new MutableTime(At.AddSeconds(3600));
        var service = Search(db, time, Policy);

        var atMax = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2), CancellationToken.None);
        Assert.AreEqual(EvidenceSearchOutcome.Ok, atMax.Outcome);
        Assert.AreEqual(2, atMax.Hits.Count, "age equal to max age is still CURRENT");
        Assert.IsTrue(atMax.Hits.All(h => h.Freshness == FreshnessState.Current && h.FreshnessEligible));
        Assert.IsNotNull(atMax.NextCursor);

        time.Now = At.AddSeconds(3601);
        var nextPage = await service.SearchAsync(
            TenantA, Req(freshness: FreshnessState.Current, size: 2, cursor: atMax.NextCursor), CancellationToken.None);
        Assert.AreEqual(0, nextPage.Hits.Count, "a cursor from before the boundary must not serve a now-stale hit");
        Assert.IsNull(nextPage.NextCursor);

        var current = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current), CancellationToken.None);
        Assert.AreEqual(0, current.Hits.Count, "max age plus one second exits the CURRENT filter");
        var stale = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Stale), CancellationToken.None);
        Assert.AreEqual(3, stale.Hits.Count);
        Assert.IsTrue(stale.Hits.All(h => !h.FreshnessEligible), "stale evidence is never eligible");
        Assert.AreEqual(1, stale.Hits.Select(h => h.FreshnessEvaluatedAt).Distinct().Count());
        Assert.AreNotEqual(atMax.Hits[0].FreshnessEvaluatedAt, stale.Hits[0].FreshnessEvaluatedAt,
            "each request records its own server evaluation instant, never the earlier one");
        StringAssert.StartsWith(stale.Hits[0].FreshnessEvaluatedAt, "2026-11-02T10:00:01");
    }

    private sealed class MutablePolicies : ISourceFreshnessPolicyResolver
    {
        public Func<Guid, SourceFreshnessPolicyResolution?> Resolve { get; set; } = _ => null;
        public Task<SourceFreshnessPolicyResolution?> ResolveAsync(Guid t, Guid s, CancellationToken ct) =>
            Task.FromResult(Resolve(s));
    }

    private sealed class MutableRevisions : ISourceRevisionEvidenceProvider
    {
        public SourceRevisionEvidence Evidence { get; set; } = new(false, false, false);
        public Task<SourceRevisionEvidence> GetAsync(Guid t, Guid r, CancellationToken ct) => Task.FromResult(Evidence);
    }

    private static SourceFreshnessPolicyResolution Both(SourceFreshnessPolicy p) => new(p, p);

    /// <summary>
    /// VER-P0-09 (#486): the registry policy, its version and the revision proof are re-read on every
    /// request, including a next-page request that carries an older cursor. A policy that shrinks,
    /// disappears or drifts from the asserted version, or a replacement proven mid-pagination, can
    /// never keep an indexed record in the CURRENT filter.
    /// </summary>
    [TestMethod]
    public async Task PolicyVersionAndRevisionChangesApplyToTheVeryNextPageAndRequest()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        foreach (var (key, word) in new[] { ("r1", "alpha"), ("r2", "beta"), ("r3", "gamma") })
            await SeedAsync(db, TenantA, key, word, verify: true);
        var policies = new MutablePolicies { Resolve = _ => Both(Policy) };
        var revisions = new MutableRevisions();
        var time = new MutableTime(At.AddMinutes(30));
        var service = new EfEvidenceSearchService(db, new EfEvidenceFreshnessService(db, policies, revisions, time));

        var first = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2), CancellationToken.None);
        Assert.AreEqual(2, first.Hits.Count);
        Assert.IsNotNull(first.NextCursor);
        var positive = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2, cursor: first.NextCursor), CancellationToken.None);
        Assert.AreEqual(1, positive.Hits.Count, "positive control: unchanged policy keeps the next page CURRENT");

        // New policy version with a window the 30 minute old retrieval no longer fits.
        policies.Resolve = _ => Both(Policy with { PolicyVersion = "v2", MaxRetrievalAgeSeconds = 60 });
        var afterShrink = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2, cursor: first.NextCursor), CancellationToken.None);
        Assert.AreEqual(0, afterShrink.Hits.Count, "a cursor from before the policy change must not serve CURRENT hits");
        var labelled = await service.SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.AreEqual(3, labelled.Hits.Count);
        Assert.IsTrue(labelled.Hits.All(h => h.Freshness == FreshnessState.Stale && !h.FreshnessEligible));

        // Registry policy drifts from the policy the evidence was asserted under: Unknown, never CURRENT.
        policies.Resolve = _ => new(Policy with { PolicyVersion = "v3" }, Policy);
        var drift = await service.SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.IsTrue(drift.Hits.All(h => h.Freshness == FreshnessState.Unknown && !h.FreshnessEligible));
        Assert.AreEqual(0, (await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current), CancellationToken.None)).Hits.Count);

        // Policy withdrawn entirely: fail closed.
        policies.Resolve = _ => null;
        Assert.IsTrue((await service.SearchAsync(TenantA, Req(), CancellationToken.None)).Hits
            .All(h => h.Freshness == FreshnessState.Unknown && !h.FreshnessEligible));

        // Restore the policy, then a verified replacement arrives between page 1 and page 2.
        policies.Resolve = _ => Both(Policy);
        var again = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2), CancellationToken.None);
        revisions.Evidence = new(true, true, false);
        var unproven = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2, cursor: again.NextCursor), CancellationToken.None);
        Assert.AreEqual(1, unproven.Hits.Count, "positive control: an unauthenticated replacement claim does not supersede");
        revisions.Evidence = new(true, true, true);
        var superseded = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 2, cursor: again.NextCursor), CancellationToken.None);
        Assert.AreEqual(0, superseded.Hits.Count, "a proven replacement removes the hit from the next CURRENT page");
        var honest = await service.SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.IsTrue(honest.Hits.All(h => h.Freshness == FreshnessState.Superseded && !h.FreshnessEligible));
    }

    /// <summary>VER-P0-09 (#486): a per-source max age decides each hit; sources never share a window.</summary>
    [TestMethod]
    public async Task EachSourceUsesItsOwnMaxAgeInOneSearch()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var shortRef = await SeedAsync(db, TenantA, "short", "alpha", verify: true);
        var longRef = await SeedAsync(db, TenantA, "long", "beta", verify: true);
        var shortSource = (await db.TenantSourceRegistryEntries.AsNoTracking()
            .Where(e => e.TenantId == TenantA && e.CanonicalKey.EndsWith("/short")).Select(e => e.Id).ToListAsync()).Single();
        var policies = new MutablePolicies
        {
            Resolve = id => Both(id == shortSource ? Policy with { MaxRetrievalAgeSeconds = 600 } : Policy with { MaxRetrievalAgeSeconds = 86_400 }),
        };
        var time = new MutableTime(At.AddHours(1));
        var service = new EfEvidenceSearchService(db, new EfEvidenceFreshnessService(db, policies, new MutableRevisions(), time));

        var current = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current), CancellationToken.None);
        CollectionAssert.AreEqual(new[] { longRef }, current.Hits.Select(h => h.EvidenceRef).ToArray());
        var stale = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Stale), CancellationToken.None);
        CollectionAssert.AreEqual(new[] { shortRef }, stale.Hits.Select(h => h.EvidenceRef).ToArray());
    }

    /// <summary>VER-P0-09 (#486): a larger result set pages with no gap or duplicate, then ends with no cursor.</summary>
    [TestMethod]
    public async Task HighVolumePagingVisitsEveryVerifiedRecordExactlyOnce()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var expected = new List<string>();
        for (var i = 0; i < 30; i++)
            expected.Add(await SeedAsync(db, TenantA, "bulk" + i, "word" + i, verify: true));
        await SeedAsync(db, TenantA, "unverified", "skipped", verify: false);
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);

        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await service.SearchAsync(TenantA, Req(freshness: FreshnessState.Current, size: 7, cursor: cursor), CancellationToken.None);
            Assert.AreEqual(EvidenceSearchOutcome.Ok, page.Outcome);
            Assert.IsTrue(page.Hits.Count <= 7);
            seen.AddRange(page.Hits.Select(h => h.EvidenceRef));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null && pages < 20);

        Assert.AreEqual(5, pages, "30 records at 7 per page");
        Assert.AreEqual(30, seen.Distinct().Count(), "no duplicate across pages");
        CollectionAssert.AreEquivalent(expected, seen, "no gap and no unverified record");
    }

    [TestMethod]
    public async Task FiltersNarrowResultsByJurisdictionTypeSourceAndDate()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        var source = await db.TenantRawRetrievals.AsNoTracking().Select(r => r.SourceEntryId).SingleAsync();
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);

        async Task<int> Count(EvidenceSearchRequest r) => (await service.SearchAsync(TenantA, r, CancellationToken.None)).Hits.Count;
        Assert.AreEqual(1, await Count(Req(jurisdiction: "GB-UK", type: "Statute", source: source, from: At.AddMinutes(-1), to: At.AddMinutes(1))));
        Assert.AreEqual(0, await Count(Req(jurisdiction: "dz")));
        Assert.AreEqual(0, await Count(Req(type: "court_record")));
        Assert.AreEqual(0, await Count(Req(source: Guid.NewGuid())));
        Assert.AreEqual(0, await Count(Req(from: At.AddHours(1))));
        Assert.AreEqual(0, await Count(Req(to: At.AddHours(-1))));
    }

    [TestMethod]
    public async Task ProvenanceFiltersMatchTheStoredParserIdentityExactly()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);
        var name = VeritasAtlas.Domain.Parsing.UkLegislationParserV1.Name;
        var version = VeritasAtlas.Domain.Parsing.UkLegislationParserV1.Version;

        async Task<int> Count(EvidenceSearchRequest r) => (await service.SearchAsync(TenantA, r, CancellationToken.None)).Hits.Count;
        Assert.AreEqual(1, await Count(Req()));
        Assert.AreEqual(1, await Count(Req(parser: name, parserVersion: version)));
        Assert.AreEqual(1, await Count(Req(parser: name)));
        Assert.AreEqual(0, await Count(Req(parser: name.ToUpperInvariant())));
        Assert.AreEqual(0, await Count(Req(parser: name + "-other")));
        Assert.AreEqual(0, await Count(Req(parser: name, parserVersion: version + ".1")));

        // A cursor minted without the provenance filter cannot be replayed with one.
        var first = await service.SearchAsync(TenantA, Req(size: 1), CancellationToken.None);
        await SeedAsync(db, TenantA, "r2", "beta", verify: true);
        var paged = await service.SearchAsync(TenantA, Req(size: 1), CancellationToken.None);
        Assert.IsNotNull(paged.NextCursor);
        var replay = await service.SearchAsync(TenantA, Req(size: 1, cursor: paged.NextCursor, parser: name), CancellationToken.None);
        Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest, replay.Outcome);
        Assert.AreEqual(EvidenceSearchOutcome.Ok, first.Outcome);
    }

    [TestMethod]
    public async Task SubjectFilterMustMatchTheSameVerifiedChunkAsTheQuery()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        await SeedAsync(db, TenantA, "r2", "beta", verify: true);
        await SeedAsync(db, TenantB, "r3", "gamma", verify: true);
        await SeedAsync(db, TenantA, "r4", "delta", verify: false);
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);

        async Task<EvidenceSearchPage> Run(EvidenceSearchRequest r, Guid? tenant = null) =>
            await service.SearchAsync(tenant ?? TenantA, r, CancellationToken.None);
        Assert.AreEqual(2, (await Run(Req())).Hits.Count, "positive control: both verified records match the query");
        var alpha = await Run(Req(subject: "alpha"));
        Assert.AreEqual(1, alpha.Hits.Count);
        StringAssert.Contains(alpha.Hits[0].Snippet, "alpha");
        Assert.AreEqual(1, (await Run(Req(subject: " BETA "))).Hits.Count, "subject is case-insensitive full text");
        Assert.AreEqual(0, (await Run(Req(subject: "nonexistent"))).Hits.Count);
        Assert.AreEqual(0, (await Run(Req(subject: "delta"))).Hits.Count, "unverified evidence is never reachable through a subject");
        Assert.AreEqual(0, (await Run(Req(subject: "gamma"))).Hits.Count, "a foreign tenant's text is never reachable");
        Assert.AreEqual(1, (await Run(Req(subject: "gamma"), TenantB)).Hits.Count);

        var paged = await Run(Req(size: 1));
        Assert.IsNotNull(paged.NextCursor);
        var replay = await Run(Req(size: 1, cursor: paged.NextCursor, subject: "alpha"));
        Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest, replay.Outcome, "a cursor minted without a subject cannot be replayed with one");
    }

    [TestMethod]
    public async Task CursorPagingIsStableAndTamperedOrForeignCursorsAreRefused()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var expected = new List<string>();
        foreach (var (key, word) in new[] { ("r1", "alpha"), ("r2", "beta"), ("r3", "gamma") })
            expected.Add(await SeedAsync(db, TenantA, key, word, verify: true));
        expected.Sort(StringComparer.Ordinal);
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);

        var first = await service.SearchAsync(TenantA, Req(size: 2), CancellationToken.None);
        Assert.AreEqual(2, first.Hits.Count);
        Assert.IsNotNull(first.NextCursor);
        var second = await service.SearchAsync(TenantA, Req(size: 2, cursor: first.NextCursor), CancellationToken.None);
        Assert.AreEqual(1, second.Hits.Count);
        Assert.IsNull(second.NextCursor);
        var all = first.Hits.Concat(second.Hits).Select(h => h.EvidenceRef).ToList();
        Assert.AreEqual(3, all.Distinct().Count(), "no duplicates or gaps across pages");
        CollectionAssert.AreEquivalent(expected, all);

        foreach (var bad in new[]
                 {
                     first.NextCursor + "x", "not-base64!!", Convert.ToBase64String("forged|ev1:x"u8.ToArray()),
                 })
        {
            var refused = await service.SearchAsync(TenantA, Req(size: 2, cursor: bad), CancellationToken.None);
            Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest, refused.Outcome);
        }

        // Bound to the tenant and to the exact filter set that produced it.
        Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest,
            (await service.SearchAsync(TenantB, Req(size: 2, cursor: first.NextCursor), CancellationToken.None)).Outcome);
        Assert.AreEqual(EvidenceSearchOutcome.InvalidRequest,
            (await service.SearchAsync(TenantA, Req(size: 2, jurisdiction: "gb-uk", cursor: first.NextCursor), CancellationToken.None)).Outcome);
    }

    [TestMethod]
    public async Task SnippetIsTruncatedAndComesOnlyFromTheMatchingChunk()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var filler = " " + string.Concat(Enumerable.Repeat("word ", 200));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true, filler: filler);
        var time = new MutableTime(At.AddMinutes(30));
        var service = Search(db, time, Policy);

        var hit = (await service.SearchAsync(TenantA, Req(q: "alpha"), CancellationToken.None)).Hits.Single();
        Assert.IsNotNull(hit.Snippet);
        Assert.AreEqual(EvidenceSearchLimits.MaxSnippetLength, hit.Snippet.Length);
        Assert.IsTrue(hit.Snippet.StartsWith("Section alpha.", StringComparison.Ordinal));

        var other = (await service.SearchAsync(TenantA, Req(q: "word"), CancellationToken.None)).Hits.Single();
        Assert.AreEqual(hit.EvidenceRef, other.EvidenceRef);
        Assert.AreEqual(hit.Snippet, other.Snippet, "same chunk, same bounded snippet");
        Assert.AreEqual(0, (await service.SearchAsync(TenantB, Req(q: "alpha"), CancellationToken.None)).Hits.Count);
    }

    [TestMethod]
    public async Task HostileQueryStringsAreHarmlessTextAndNeverBreakTheStore()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        await SeedAsync(db, TenantA, "r1", "alpha", verify: true);
        var service = Search(db, new MutableTime(At.AddMinutes(30)), Policy);

        foreach (var hostile in new[]
                 {
                     "'; DROP TABLE tenant_evidence_chunks; --", "section & | ! ( ) :* <->", "\" OR 1=1 --",
                     "%_\\", "((((", "section:*", new string('a', EvidenceSearchLimits.MaxQueryLength),
                 })
        {
            var page = await service.SearchAsync(TenantA, Req(q: hostile), CancellationToken.None);
            Assert.AreEqual(EvidenceSearchOutcome.Ok, page.Outcome, hostile);
        }

        var intact = await service.SearchAsync(TenantA, Req(), CancellationToken.None);
        Assert.AreEqual(1, intact.Hits.Count, "the store is unchanged by hostile queries");
    }

    private sealed class RecordingSearch : IEvidenceSearchService
    {
        public int Calls;
        public Guid? Tenant;
        public EvidenceSearchRequest? Last;

        public Task<EvidenceSearchPage> SearchAsync(Guid tenantId, EvidenceSearchRequest request, CancellationToken ct)
        {
            Calls++;
            Tenant = tenantId;
            Last = request;
            return Task.FromResult(new EvidenceSearchPage(EvidenceSearchOutcome.Ok, [], null));
        }
    }

    [TestMethod]
    public async Task EndpointRequiresAuthenticationAndAValidTenantAndReadsOnlyTheClaim()
    {
        var recording = new RecordingSearch();
        using var factory = new ApiFactory(recording);
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<JwtTokenService>();
        const string Path = "/api/v1/tenant-evidence/search?q=section";

        using (var anonymous = await client.GetAsync(Path))
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        foreach (var bearer in new[]
                 {
                     tokens.CreateToken("synthetic-op", "operator").Token,
                     Sign("synthetic-x", "analyst", ["not-a-uuid"]),
                     Sign("synthetic-x", "analyst", [TenantA.ToString("D"), TenantB.ToString("D")]),
                 })
        {
            using var response = await Get(client, Path, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
            StringAssert.Contains(await response.Content.ReadAsStringAsync(), "tenant_required");
        }

        Assert.AreEqual(0, recording.Calls, "no search without a valid tenant");

        var good = Sign("synthetic-an", "analyst", [TenantA.ToString("D")]);
        using (var ok = await Get(client, Path + "&freshness=current&limit=5&jurisdiction=gb-uk&parser=p1&parser_version=2.0&subject=alpha&tenant=" + TenantB, good))
        {
            Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
            StringAssert.Contains(await ok.Content.ReadAsStringAsync(), "results");
        }

        Assert.AreEqual(TenantA, recording.Tenant, "the tenant is the signed claim, never a request parameter");
        Assert.AreEqual(FreshnessState.Current, recording.Last!.Freshness);
        Assert.AreEqual(5, recording.Last.PageSize);
        Assert.AreEqual("p1", recording.Last.ParserName);
        Assert.AreEqual("2.0", recording.Last.ParserVersion);
        Assert.AreEqual("alpha", recording.Last.Subject);
    }

    [TestMethod]
    public async Task EndpointRejectsInvalidParametersWithoutSearching()
    {
        var recording = new RecordingSearch();
        using var factory = new ApiFactory(recording);
        using var client = factory.CreateClient();
        var good = Sign("synthetic-an", "analyst", [TenantA.ToString("D")]);

        foreach (var path in new[]
                 {
                     "/api/v1/tenant-evidence/search?q=a&freshness=7",
                     "/api/v1/tenant-evidence/search?q=a&freshness=Nope", "/api/v1/tenant-evidence/search?q=a&source=not-a-guid",
                 })
        {
            using var response = await Get(client, path, good);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, path);
        }

        Assert.AreEqual(0, recording.Calls, "invalid parameters must not reach the search service");
    }

    private sealed class FixedHits : IEvidenceSearchService
    {
        public Task<EvidenceSearchPage> SearchAsync(Guid tenantId, EvidenceSearchRequest request, CancellationToken ct) =>
            Task.FromResult(new EvidenceSearchPage(
                EvidenceSearchOutcome.Ok,
                [new EvidenceSearchHit(
                    "synthetic-ref-1", Uri, Guid.Parse("c3333333-3333-4333-8333-333333333333"), "gb-uk", "statute",
                    "Verified", At, FreshnessState.Superseded, false, "superseded-by-newer-revision", "2026-11-02T11:00:00Z",
                    "synthetic-parser", "9.9")],
                "next-cursor"));
    }

    /// <summary>
    /// Pins the wire contract the analyst UI (apps/web evidenceSearch.ts, #161) parses: camelCase
    /// property names, the freshness enum as its number (Current=0, Stale=1, Unknown=2, Superseded=3),
    /// and no total count.
    /// </summary>
    [TestMethod]
    public async Task ResponseWireShapeMatchesTheAnalystUiContract()
    {
        using var factory = new ApiFactory(new FixedHits());
        using var client = factory.CreateClient();
        var good = Sign("synthetic-an", "analyst", [TenantA.ToString("D")]);

        using var response = await Get(client, "/api/v1/tenant-evidence/search?q=section", good);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        CollectionAssert.AreEquivalent(new[] { "results", "nextCursor" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual("next-cursor", root.GetProperty("nextCursor").GetString());
        var hit = root.GetProperty("results")[0];
        CollectionAssert.AreEquivalent(
            new[]
            {
                "evidenceRef", "sourceUri", "sourceEntryId", "jurisdiction", "sourceType", "attestationState",
                "retrievedAtUtc", "freshness", "freshnessEligible", "freshnessReason", "freshnessEvaluatedAt",
                "parserName", "parserVersion", "snippet",
            },
            hit.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual(System.Text.Json.JsonValueKind.Number, hit.GetProperty("freshness").ValueKind);
        Assert.AreEqual(3, hit.GetProperty("freshness").GetInt32(), "Superseded");
        Assert.IsFalse(hit.GetProperty("freshnessEligible").GetBoolean());
        Assert.AreEqual("superseded-by-newer-revision", hit.GetProperty("freshnessReason").GetString());
        Assert.AreEqual("synthetic-parser", hit.GetProperty("parserName").GetString());
        Assert.AreEqual("9.9", hit.GetProperty("parserVersion").GetString());
    }

    private static async Task<HttpResponseMessage> Get(HttpClient client, string path, string bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request);
    }

    private static string Sign(string name, string role, string[] tenants)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Role, role),
        };
        claims.AddRange(tenants.Select(t => new Claim(TenantClaim.Type, t)));
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: RuntimeSecurity.DefaultJwtIssuer,
            audience: RuntimeSecurity.DefaultJwtAudience,
            claims: claims,
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningSecret)), SecurityAlgorithms.HmacSha256)));
    }

    private sealed class ApiFactory(IEvidenceSearchService search) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0009");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                services.AddSingleton(search);
            });
        }
    }

    internal static async Task<string> SeedAsync(VeritasAtlasDbContext db, Guid tenant, string key, string word, bool verify, string filler = "")
    {
        var doc = $"<Legislation SchemaVersion=\"1\"><P1 id=\"s1\">Section {word}.{filler}</P1></Legislation>";
        var source = await new EfTenantSourceRegistry(db, TimeProvider.System)
            .CreateAsync(tenant, "https://example.test/" + key, "synthetic-seeder", CancellationToken.None);
        var recorded = await new EfTenantRawRetrievalLedger(db, TimeProvider.System).RecordAsync(
            tenant, new RawRetrievalInput(source!.Id, key, Uri, At, Encoding.UTF8.GetBytes(doc)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RawRetrievalRecordOutcome.Recorded, recorded.Outcome);
        var retrieval = recorded.Record!.Id;
        var run = (await new EfEvidenceParseService(db, TimeProvider.System)
            .ParseAsync(tenant, retrieval, "synthetic-seeder", CancellationToken.None)).Run!.Id;
        if (!verify)
        {
            return await db.TenantEvidenceChunks.AsNoTracking()
                .Where(c => c.TenantId == tenant && c.ParseRunId == run)
                .Select(c => c.ParentEvidenceRef).FirstAsync();
        }

        var attested = await new EfTenantRetrievalAttestationLedger(db, TimeProvider.System).RecordAsync(
            tenant,
            new RetrievalAttestationInput(
                retrieval, "k-" + key, "synthetic-retriever", "synthetic-publisher", PublisherBindingMechanism.SourceRegistry,
                "registry-entry-1", SourceAuthenticationResult.Authenticated, "gb-uk", AttestedSourceType.Statute, At.AddMinutes(5)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RetrievalAttestationRecordOutcome.Recorded, attested.Outcome);
        var verified = await new EfEvidenceVerificationService(db, new EchoVerifier(), new FixedTimeAt(At.AddHours(2)))
            .VerifyAsync(tenant, run, new EvidenceClassificationExpectation("gb-uk", "statute"), "synthetic-verifier", CancellationToken.None);
        Assert.AreEqual(EvidenceVerificationOutcome.Verified, verified.Outcome);
        return verified.Verification!.ParentEvidenceRef;
    }

    private sealed class FixedTimeAt(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static string? Database()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += "_evidencesearch";
        return builder.ConnectionString;
    }

    private static DbContextOptions<VeritasAtlasDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options;

    private static async Task ResetAsync(string connectionString)
    {
        await using var db = new VeritasAtlasDbContext(Options(connectionString));
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }
}
