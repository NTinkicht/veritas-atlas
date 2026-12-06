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
/// VER-P1-06 slice 3: tenant-scoped retrieval reliability counts. Refusals are proven before the store is touched
/// (with a positive control); counts, the 30-day window and tenant isolation run against real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_qualityret</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantQualityRetrievalTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-quality/retrieval";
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
    public async Task CountsMatchSeededAttemptsWithinTheWindowAndStayTenantScopedOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();

        using var empty = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        var none = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, none.GetProperty("totalAttempts").GetInt32());
        Assert.AreEqual(5, none.GetProperty("failedByClass").EnumerateObject().Count(), "all five classes are always present");

        var now = DateTime.UtcNow;
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            // Attempts reference a source entry and a raw retrieval through foreign keys; the reset-per-test
            // database seeds rows directly with those checks off.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            db.TenantFetchAttempts.AddRange(
                Attempt(TenantA, "succeeded", null, now.AddDays(-1)),
                Attempt(TenantA, "succeeded", null, now.AddDays(-29)),
                Attempt(TenantA, "failed", "network", now.AddHours(-2)),
                Attempt(TenantA, "failed", "network", now.AddDays(-3)),
                Attempt(TenantA, "failed", "timeout", now.AddDays(-4)),
                Attempt(TenantA, "failed", "http_status", now.AddDays(-5)),
                Attempt(TenantA, "failed", "policy_denied", now.AddDays(-6)),
                Attempt(TenantA, "succeeded", null, now.AddDays(-31)),                 // outside the window
                Attempt(TenantA, "failed", "size_limit", now.AddDays(-45)),            // outside the window
                Attempt(TenantB, "failed", "timeout", now.AddDays(-1)),
                Attempt(TenantB, "succeeded", null, now.AddDays(-1)));
            await db.SaveChangesAsync();
        }

        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(7, json.GetProperty("totalAttempts").GetInt32());
        Assert.AreEqual(2, json.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(5, json.GetProperty("failed").GetInt32());
        var byClass = json.GetProperty("failedByClass");
        Assert.AreEqual(2, byClass.GetProperty("network").GetInt32());
        Assert.AreEqual(1, byClass.GetProperty("timeout").GetInt32());
        Assert.AreEqual(1, byClass.GetProperty("http_status").GetInt32());
        Assert.AreEqual(0, byClass.GetProperty("size_limit").GetInt32(), "the 45-day-old failure is outside the window");
        Assert.AreEqual(1, byClass.GetProperty("policy_denied").GetInt32());
        Assert.AreEqual(
            json.GetProperty("totalAttempts").GetInt32(),
            json.GetProperty("succeeded").GetInt32() + json.GetProperty("failed").GetInt32());

        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantB));
        var otherJson = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(2, otherJson.GetProperty("totalAttempts").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("failedByClass").GetProperty("timeout").GetInt32());

        // Counts only: no URI, source id or attempt key in the body.
        var text = await (await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA)))
            .Content.ReadAsStringAsync();
        Assert.IsFalse(text.Contains("example.invalid") || text.Contains("attempt-key"), text);
    }

    private static TenantFetchAttempt Attempt(Guid tenant, string outcome, string? failureClass, DateTime attemptedAt) => new()
    {
        TenantId = tenant,
        Id = Guid.NewGuid(),
        SourceEntryId = Guid.NewGuid(),
        AttemptKey = "attempt-key-" + Guid.NewGuid().ToString("N"),
        RequestedUri = "https://example.invalid/synthetic",
        Outcome = outcome,
        FailureClass = failureClass,
        HttpStatus = failureClass == "http_status" ? 503 : outcome == "succeeded" ? 200 : null,
        RawRetrievalId = outcome == "succeeded" ? Guid.NewGuid() : null,
        AttemptedAtUtc = attemptedAt,
        CreatedAtUtc = attemptedAt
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
        builder.Database += "_qualityret";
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
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult(new TenantRetrievalReliabilitySummary(
                asOfUtc, asOfUtc.AddDays(-30), 0, 0, 0, new Dictionary<string, int>()));
        }

        public Task<TenantParseReliabilitySummary> GetParseReliabilityAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");

        public Task<TenantCoverageSummary> GetCoverageAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");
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
