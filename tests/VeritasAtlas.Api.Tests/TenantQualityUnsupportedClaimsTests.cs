using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Parsing;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-06 slice 9: on-demand unsupported-claim rate. Refusals are proven before the service is touched (with a
/// positive control). Numbers are checked against a raw fixture on a real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_unsupportedclaims</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantQualityUnsupportedClaimsTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-quality/unsupported-claims";
    private const string Uri = "https://www.legislation.gov.uk/synthetic/act/1/data.xml";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly DateTime At = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
    // Policy TTL is one hour: evidence retrieved at At is stale at Now, evidence retrieved from At+3h is fresh.
    private static readonly DateTime Now = At.AddHours(3).AddMinutes(30);
    private static readonly SourceFreshnessPolicy Policy = new("p1", "v1", "synthetic", true, 3600, "etag", false, "registry");

    private static string Token(string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign("synthetic-" + role, [role], [tenant.ToString("D")]);

    [TestMethod]
    public async Task OnlyASingleAdminOfTheTokenTenantReachesTheService()
    {
        var service = new CountingService();
        using var factory = new ApiFactory(service: service);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["admin"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["admin"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     Token("operator", TenantA), Token("analyst", TenantA), Token("reviewer", TenantA),
                     Token("publisher", TenantA), Token("intruder", TenantA),
                 })
        {
            using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(Route);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, service.Calls, "a refused caller must never reach the service");

        using var ok = await TenantInvestigationEvidenceItemTests.Send(
            client, HttpMethod.Get, $"{Route}?tenant={TenantB}", Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
        Assert.AreEqual(TenantA, service.Tenants.Single());
        var json = await ok.Content.ReadFromJsonAsync<JsonElement>();
        var counts = json.GetProperty("unsupportedClaims");
        CollectionAssert.AreEquivalent(new[] { "unsupported", "evaluated", "window" }, counts.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual(2, counts.GetProperty("unsupported").GetInt32());
        Assert.AreEqual(5, counts.GetProperty("evaluated").GetInt32());
        Assert.AreEqual(500, counts.GetProperty("window").GetInt32());
    }

    [TestMethod]
    public async Task RealValidatorNumbersMatchTheRawFixtureAndStayTenantScoped()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        await using (var seed = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            // Newest verification first: e3 (3 claims, fresh), e2 (1 claim, fresh), e1 (2 claims, stale).
            await SeedAsync(seed, TenantA, "e1", 2, At, At.AddHours(1));
            await SeedAsync(seed, TenantA, "e2", 1, At.AddHours(3), At.AddHours(3).AddMinutes(10));
            await SeedAsync(seed, TenantA, "e3", 3, At.AddHours(3).AddMinutes(5), At.AddHours(3).AddMinutes(20));
            await SeedAsync(seed, TenantB, "e4", 5, At, At.AddHours(1));
        }

        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        async Task<(int U, int E, int W)> Run(Guid tenant, int window)
        {
            var s = await Service(db, window).GetAsync(tenant, Now, CancellationToken.None);
            return (s.Unsupported, s.Evaluated, s.Window);
        }

        Assert.AreEqual((2, 6, 500), await Run(TenantA, 500));
        Assert.AreEqual((0, 3, 3), await Run(TenantA, 3), "window of 3 covers only the newest evidence");
        Assert.AreEqual((0, 4, 4), await Run(TenantA, 4));
        Assert.AreEqual((1, 5, 5), await Run(TenantA, 5), "the window may end inside an evidence item's claims");
        Assert.AreEqual((5, 5, 500), await Run(TenantB, 500), "tenant B is evaluated alone");
        Assert.AreEqual((0, 0, 500), await Run(Guid.Parse("c3333333-3333-4333-8333-333333333333"), 500), "empty tenant");

        // Same numbers through the HTTP surface, wired to the real validator at a fixed clock.
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var counts = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unsupportedClaims");
        Assert.AreEqual(2, counts.GetProperty("unsupported").GetInt32());
        Assert.AreEqual(6, counts.GetProperty("evaluated").GetInt32());
        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantB));
        var otherCounts = (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unsupportedClaims");
        Assert.AreEqual(5, otherCounts.GetProperty("unsupported").GetInt32());
        Assert.AreEqual(5, otherCounts.GetProperty("evaluated").GetInt32());
    }

    [TestMethod]
    public async Task WindowIsExactlyFiveHundredClaimsAndNothingBeyondIsCounted()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        // Rows are seeded for real; only claim volume and the verdict are faked so 501 claims stay cheap.
        await SeedAsync(db, TenantA, "newest", 1, At, At.AddHours(2));
        await SeedAsync(db, TenantA, "older", 1, At, At.AddHours(1));
        var newestRef = await RefOf(db, TenantA, At.AddHours(2));
        var olderRef = await RefOf(db, TenantA, At.AddHours(1));

        foreach (var (newest, older, expected) in new[] { (499, 10, 500), (500, 10, 500), (501, 10, 500), (3, 2, 5) })
        {
            var validator = new RejectOlderValidator(olderRef);
            var service = new EfUnsupportedClaimRateService(
                db, new CountingExtractor(new Dictionary<string, int> { [newestRef] = newest, [olderRef] = older }), validator);
            var summary = await service.GetAsync(TenantA, Now, CancellationToken.None);
            Assert.AreEqual(expected, summary.Evaluated, $"{newest}+{older}");
            Assert.AreEqual(500, summary.Window);
            // Only the claims of the older item inside the window are unsupported: 500-499=1, 0, 0 and all 2.
            Assert.AreEqual(Math.Max(0, expected - Math.Min(newest, 500)), summary.Unsupported, $"{newest}+{older}");
        }
    }

    [TestMethod]
    public async Task OlderClaimsAreFoundBeyondManyNewerClaimlessVerifications()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        await SeedAsync(db, TenantA, "old", 2, At, At.AddHours(1));
        for (var i = 0; i < 5; i++)
            await SeedAsync(db, TenantA, "bare" + i, 0, At.AddHours(3), At.AddHours(4).AddMinutes(i), claimless: true);

        // Page size 2 forces the scan across several pages of newer rows that yield no claims.
        var summary = await new EfUnsupportedClaimRateService(db, new ClaimExtractionV1(), Validator(db), 500, 2)
            .GetAsync(TenantA, Now, CancellationToken.None);
        Assert.AreEqual(2, summary.Evaluated, "claims behind newer claimless evidence must still be evaluated");
        Assert.AreEqual(2, summary.Unsupported);
    }

    private static EfUnsupportedClaimRateService Service(VeritasAtlasDbContext db, int window) =>
        new(db, new ClaimExtractionV1(), Validator(db), window);

    private static EfClaimEvidenceValidationService Validator(VeritasAtlasDbContext db) =>
        new(db, new EfEvidenceFreshnessService(db, new FixedPolicies(), new NoProofRevisions(), new FixedTime()));

    private static async Task<string> RefOf(VeritasAtlasDbContext db, Guid tenant, DateTime verifiedAt) =>
        await db.TenantEvidenceVerifications.AsNoTracking()
            .Where(v => v.TenantId == tenant && v.CreatedAtUtc == verifiedAt).Select(v => v.ParentEvidenceRef).SingleAsync();

    private static async Task SeedAsync(
        VeritasAtlasDbContext db, Guid tenant, string key, int claims, DateTime retrievedAt, DateTime verifiedAt, bool claimless = false)
    {
        var sentences = claimless
            ? $"<P1 id=\"s1\">Section {key}.</P1>"
            : string.Concat(Enumerable.Range(1, claims).Select(i => $"<P1 id=\"s{i}\">The operator shall act {key} {i}.</P1>"));
        var doc = $"<Legislation SchemaVersion=\"1\">{sentences}</Legislation>";
        var source = await new EfTenantSourceRegistry(db, TimeProvider.System)
            .CreateAsync(tenant, "https://example.test/" + key, "synthetic-seeder", CancellationToken.None);
        var recorded = await new EfTenantRawRetrievalLedger(db, TimeProvider.System).RecordAsync(
            tenant, new RawRetrievalInput(source!.Id, key, Uri, retrievedAt, Encoding.UTF8.GetBytes(doc)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RawRetrievalRecordOutcome.Recorded, recorded.Outcome);
        var run = (await new EfEvidenceParseService(db, TimeProvider.System)
            .ParseAsync(tenant, recorded.Record!.Id, "synthetic-seeder", CancellationToken.None)).Run!.Id;
        var attested = await new EfTenantRetrievalAttestationLedger(db, TimeProvider.System).RecordAsync(
            tenant,
            new RetrievalAttestationInput(
                recorded.Record.Id, "k-" + key, "synthetic-retriever", "synthetic-publisher", PublisherBindingMechanism.SourceRegistry,
                "registry-entry-1", SourceAuthenticationResult.Authenticated, "gb-uk", AttestedSourceType.Statute, retrievedAt.AddMinutes(5)),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RetrievalAttestationRecordOutcome.Recorded, attested.Outcome);
        var verified = await new EfEvidenceVerificationService(db, new EchoVerifier(), new FixedTime(verifiedAt))
            .VerifyAsync(tenant, run, new EvidenceClassificationExpectation("gb-uk", "statute"), "synthetic-verifier", CancellationToken.None);
        Assert.AreEqual(EvidenceVerificationOutcome.Verified, verified.Outcome);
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
        builder.Database += "_unsupportedclaims";
        return builder.ConnectionString;
    }

    private sealed class FixedPolicies : ISourceFreshnessPolicyResolver
    {
        public Task<SourceFreshnessPolicyResolution?> ResolveAsync(Guid t, Guid s, CancellationToken ct) =>
            Task.FromResult<SourceFreshnessPolicyResolution?>(new(Policy, Policy));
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

    private sealed class FixedTime(DateTime? utc = null) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc ?? Now, TimeSpan.Zero);
    }

    private sealed class CountingExtractor(Dictionary<string, int> perRef) : IClaimExtractor
    {
        public ClaimExtractionResult Extract(Guid tenantId, IReadOnlyList<EvidenceChunk> chunks)
        {
            var evidenceRef = chunks[0].ParentEvidenceRef;
            var claims = Enumerable.Range(0, perRef[evidenceRef]).Select(i => new ExtractedClaim(
                tenantId, "k" + i, "q", new ClaimEvidenceSpan(evidenceRef, "s1", new string('0', 64), 0, 1), ClaimStatus.Unconfirmed)).ToList();
            return new(true, null, null, claims);
        }
    }

    private sealed class RejectOlderValidator(string rejectedRef) : IClaimEvidenceValidationService
    {
        public Task<ClaimEvidenceValidationResult> ValidateAsync(
            Guid tenantId, ClaimEvidenceValidationRequest request, CancellationToken cancellationToken)
        {
            var bad = request.Citations![0].EvidenceRef == rejectedRef;
            return Task.FromResult(new ClaimEvidenceValidationResult(
                ClaimEvidenceValidationOutcome.Validated, !bad, bad ? ClaimEvidenceCodes.Stale : null, []));
        }
    }

    private sealed class CountingService : IUnsupportedClaimRateService
    {
        private int _calls;
        public int Calls => _calls;
        public List<Guid> Tenants { get; } = [];

        public Task<TenantUnsupportedClaimSummary> GetAsync(Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult(new TenantUnsupportedClaimSummary(asOfUtc, 2, 5, 500));
        }
    }

    private sealed class ApiFactory(string? connectionString = null, IUnsupportedClaimRateService? service = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0009");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                connectionString ?? "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                if (service is not null) services.AddSingleton(service);
                else
                {
                    services.AddSingleton<TimeProvider>(new FixedTime());
                    services.AddSingleton<ISourceFreshnessPolicyResolver>(new FixedPolicies());
                    services.AddSingleton<ISourceRevisionEvidenceProvider>(new NoProofRevisions());
                }
            });
        }
    }
}
