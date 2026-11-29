using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-03 (#426): admin-only revision status endpoint. Refusals are proven before the ledger is touched
/// (with a positive control); the token tenant, never a query-string tenant, scopes the read. SYNTHETIC fixtures.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantRawRetrievalRevisionStatusTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-raw-retrievals/revision-status";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly Guid Source = Guid.Parse("c3333333-3333-4333-8333-333333333333");

    private static string Token(string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign("synthetic-" + role, [role], [tenant.ToString("D")]);

    [TestMethod]
    public async Task OnlyASingleAdminOfTheTokenTenantReachesTheLedger()
    {
        var ledger = new FakeLedger();
        using var factory = new ApiFactory(ledger);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");
        var url = $"{Route}?sourceId={Source}";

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
            using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, url, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, ledger.Calls, "a refused caller must never reach the ledger");

        using var missing = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.AreEqual(0, ledger.Calls);

        using var ok = await TenantInvestigationEvidenceItemTests.Send(
            client, HttpMethod.Get, $"{url}&tenant={TenantB}", Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
        Assert.AreEqual(1, ledger.Calls);
        Assert.AreEqual(TenantA, ledger.Tenants.Single());
    }

    [TestMethod]
    public async Task ReportsChangedWithDigestsOnlyAndNothingForAnotherTenantsSource()
    {
        var ledger = new FakeLedger();
        ledger.Rows[(TenantA, Source)] =
        [
            Row(2, "bb"), Row(1, "aa")
        ];
        using var factory = new ApiFactory(ledger);
        using var client = factory.CreateClient();
        var url = $"{Route}?sourceId={Source}";

        using var own = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, url, Token("admin", TenantA));
        var body = await own.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("changed", body.GetProperty("status").GetString());
        Assert.AreEqual("bb", body.GetProperty("latestSha256").GetString());
        Assert.AreEqual("aa", body.GetProperty("previousSha256").GetString());
        Assert.AreEqual(1, body.GetProperty("digestTransitions").GetInt32());
        CollectionAssert.AreEquivalent(
            new[]
            {
                "sourceId", "status", "latestRetrievalId", "latestSha256", "previousRetrievalId", "previousSha256",
                "digestTransitions"
            },
            body.EnumerateObject().Select(p => p.Name).ToArray());

        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, url, Token("admin", TenantB));
        Assert.AreEqual(HttpStatusCode.OK, other.StatusCode);
        var none = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("none", none.GetProperty("status").GetString());
        Assert.AreEqual(JsonValueKind.Null, none.GetProperty("latestSha256").ValueKind);
    }

    private static TenantRawRetrievalModel Row(int n, string digest) =>
        new(Guid.Parse($"00000000-0000-4000-8000-{n:D12}"), Source, "key-" + n, "https://example.test/a", digest, 10,
            new DateTime(2026, 1, n, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, n, 0, 0, 0, DateTimeKind.Utc));

    private sealed class FakeLedger : ITenantRawRetrievalLedger
    {
        public int Calls;
        public List<Guid> Tenants { get; } = [];
        public Dictionary<(Guid, Guid), IReadOnlyList<TenantRawRetrievalModel>> Rows { get; } = [];

        public Task<RawRetrievalRecordResult> RecordAsync(
            Guid tenantId, RawRetrievalInput input, string actorSubject, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TenantRawRetrievalModel?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TenantRawRetrievalModel>> ListForSourceAsync(
            Guid tenantId, Guid sourceEntryId, int limit, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Tenants.Add(tenantId);
            return Task.FromResult(Rows.TryGetValue((tenantId, sourceEntryId), out var r)
                ? r
                : (IReadOnlyList<TenantRawRetrievalModel>)[]);
        }
    }

    private sealed class ApiFactory(ITenantRawRetrievalLedger ledger) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0007");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                services.AddSingleton(ledger);
            });
        }
    }
}
