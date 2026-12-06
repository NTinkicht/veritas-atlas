using System.Net;
using System.Net.Http.Json;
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
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-06 slice 8: tenant-scoped research coverage counts. Refusals are proven before the store is touched
/// (with a positive control); counts and tenant isolation run against real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_qualitycoverage</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantQualityCoverageTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-quality/coverage";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");

    private static string Token(string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign("synthetic-" + role, [role], [tenant.ToString("D")]);

    [TestMethod]
    public async Task OnlyASingleAdminOfTheTokenTenantReachesTheStore()
    {
        var store = new CountingStore();
        using var factory = new ApiFactory(store: store);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["admin"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["admin"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["admin", "publisher"], [a]),
                     Token("operator", TenantA), Token("analyst", TenantA), Token("reviewer", TenantA),
                     Token("publisher", TenantA), Token("intruder", TenantA),
                 })
        {
            using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(Route);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, store.Calls, "a refused caller must never reach the store");

        // Positive control: a single admin is served, for the token tenant and never the query-string tenant.
        using var ok = await TenantInvestigationEvidenceItemTests.Send(
            client, HttpMethod.Get, $"{Route}?tenant={TenantB}", Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
        Assert.AreEqual(1, store.Calls);
        Assert.AreEqual(TenantA, store.Tenants.Single());
    }

    [TestMethod]
    public async Task CountsMatchSeededInvestigationsAndStayTenantScopedOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();

        using var empty = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        var none = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, none.GetProperty("totalInvestigations").GetInt32());
        Assert.AreEqual(0, none.GetProperty("evidenceItems").GetInt32());

        var now = DateTime.UtcNow;
        var a1 = Investigation(TenantA, now);
        var a2 = Investigation(TenantA, now);
        var a3 = Investigation(TenantA, now);
        var b1 = Investigation(TenantB, now);
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            // Items reference verifications through a composite foreign key; the reset-per-test database seeds
            // rows directly with those checks off.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            db.TenantInvestigations.AddRange(a1, a2, a3, b1);
            db.TenantInvestigationEvidenceItems.AddRange(
                Item(TenantA, a1.Id, now), Item(TenantA, a1.Id, now), Item(TenantA, a1.Id, now),
                Item(TenantA, a2.Id, now),
                Item(TenantB, b1.Id, now), Item(TenantB, b1.Id, now));
            await db.SaveChangesAsync();
        }

        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(3, json.GetProperty("totalInvestigations").GetInt32());
        Assert.AreEqual(2, json.GetProperty("investigationsWithEvidence").GetInt32());
        Assert.AreEqual(1, json.GetProperty("investigationsWithoutEvidence").GetInt32());
        Assert.AreEqual(4, json.GetProperty("evidenceItems").GetInt32());
        Assert.AreEqual(
            json.GetProperty("totalInvestigations").GetInt32(),
            json.GetProperty("investigationsWithEvidence").GetInt32() + json.GetProperty("investigationsWithoutEvidence").GetInt32());

        // Exactly the allow-listed fields: counts only, no id, title, subject or note.
        CollectionAssert.AreEquivalent(
            new[] { "asOfUtc", "totalInvestigations", "investigationsWithEvidence", "investigationsWithoutEvidence", "evidenceItems" },
            json.EnumerateObject().Select(p => p.Name).ToArray());
        var text = json.GetRawText();
        Assert.IsFalse(text.Contains("synthetic-title") || text.Contains("synthetic-subject") || text.Contains("synthetic-note"), text);

        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantB));
        var otherJson = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, otherJson.GetProperty("totalInvestigations").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("investigationsWithEvidence").GetInt32());
        Assert.AreEqual(2, otherJson.GetProperty("evidenceItems").GetInt32());
    }

    private static TenantInvestigation Investigation(Guid tenant, DateTime now) => new()
    {
        TenantId = tenant,
        Id = Guid.NewGuid(),
        CreationKey = "synthetic-key-" + Guid.NewGuid().ToString("N"),
        Title = "synthetic-title",
        CreatedBySubject = "synthetic-subject",
        CreatedAtUtc = now
    };

    private static TenantInvestigationEvidenceItem Item(Guid tenant, Guid investigationId, DateTime now) => new()
    {
        TenantId = tenant,
        Id = Guid.NewGuid(),
        InvestigationId = investigationId,
        EvidenceVerificationId = Guid.NewGuid(),
        Note = "synthetic-note",
        CollectedBySubject = "synthetic-subject",
        CreatedAtUtc = now
    };

    private static string? Database()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += "_qualitycoverage";
        return builder.ConnectionString;
    }

    private sealed class CountingStore : ITenantQualitySummaryStore
    {
        private int _calls;
        public int Calls => _calls;
        public List<Guid> Tenants { get; } = [];

        public Task<TenantPublicationQualitySummary> GetPublicationSummaryAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");

        public Task<TenantRetrievalReliabilitySummary> GetRetrievalReliabilityAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");

        public Task<TenantParseReliabilitySummary> GetParseReliabilityAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");

        public Task<TenantCoverageSummary> GetCoverageAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult(new TenantCoverageSummary(asOfUtc, 0, 0, 0, 0));
        }
    }

    private sealed class ApiFactory(string? connectionString = null, ITenantQualitySummaryStore? store = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0007");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                connectionString ?? "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                if (store is not null) services.AddSingleton(store);
            });
        }
    }
}
