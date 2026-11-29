using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-02: read-only editorial decision history of a publication revision. Refusals are proven before the
/// store is touched; ordering, replay and tenant isolation run against real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_revdecisions</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantPublicationDecisionTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Revisions = "/api/v1/tenant-publication-revisions";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly string Digest = new('a', 64);

    private static string Token(string? subject, string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign(subject, [role], [tenant.ToString("D")]);

    private static Task<HttpResponseMessage> Send(HttpClient c, HttpMethod m, string path, string bearer, object? body = null) =>
        TenantInvestigationEvidenceItemTests.Send(c, m, path, bearer, body);

    private static string Decisions(Guid id) => $"{Revisions}/{id}/decisions";

    [TestMethod]
    public async Task RefusedCallersNeverReachTheStore()
    {
        var store = new CountingStore();
        using var factory = new ApiFactory(store: store);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");
        var id = Guid.NewGuid();

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["publisher", "reviewer"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["intruder"], [a]),
                     Token("s", "admin", TenantA),
                 })
        {
            using var response = await Send(client, HttpMethod.Get, Decisions(id), bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(Decisions(id));
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, store.Calls, "a refused caller must never reach the store");

        // Positive control: the tenant comes from the token, never from the query string.
        using var ok = await Send(client, HttpMethod.Get, $"{Decisions(id)}?tenant={TenantB}", Token("synthetic-reviewer", "reviewer", TenantA));
        Assert.AreEqual(HttpStatusCode.NotFound, ok.StatusCode);
        Assert.AreEqual(TenantA, store.LastTenant);
        Assert.AreEqual(1, store.Calls);
    }

    [TestMethod]
    public async Task DecisionHistoryRunsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var reviewer = Token("rita", "reviewer", TenantA);
        using var created = await Send(client, HttpMethod.Post, Revisions, author,
            new { contentDigest = Digest, policyPermitsPublicDisplay = true });
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var empty = await Send(client, HttpMethod.Get, Decisions(id), author);
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        Assert.AreEqual(0, (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decisions").GetArrayLength());

        await TransitionAsync(client, author, id, "Submit", 0);
        await TransitionAsync(client, reviewer, id, "Approve", 1);
        // Replay of the same operation id adds no row.
        await TransitionAsync(client, reviewer, id, "Approve", 1);

        foreach (var role in new[] { "operator", "analyst", "reviewer", "publisher" })
        {
            using var list = await Send(client, HttpMethod.Get, Decisions(id), Token("synthetic-" + role, role, TenantA));
            Assert.AreEqual(HttpStatusCode.OK, list.StatusCode, role);
            var items = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decisions").EnumerateArray().ToList();
            CollectionAssert.AreEqual(new[] { "Submit", "Approve" }, items.Select(x => x.GetProperty("action").GetString()).ToArray(), role);
            CollectionAssert.AreEqual(new[] { 1L, 2L }, items.Select(x => x.GetProperty("version").GetInt64()).ToArray(), role);
            Assert.AreEqual("rita", items[1].GetProperty("actor").GetString());
            Assert.AreEqual("Approved", items[1].GetProperty("toState").GetString());
            Assert.AreEqual("Reviewer", items[1].GetProperty("actorRole").GetString());
        }

        // Tenant isolation: another tenant, and an unknown id, answer identically.
        using var foreign = await Send(client, HttpMethod.Get, Decisions(id), Token("synthetic-reviewer", "reviewer", TenantB));
        using var unknown = await Send(client, HttpMethod.Get, Decisions(Guid.NewGuid()), author);
        Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.AreEqual(await unknown.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
    }

    private static async Task TransitionAsync(HttpClient client, string bearer, Guid id, string action, long version)
    {
        using var response = await Send(client, HttpMethod.Post, $"{Revisions}/{id}/transitions", bearer,
            new { action, expectedVersion = version, operationId = $"op-{action}-{id:N}" });
        Assert.IsTrue(response.StatusCode == HttpStatusCode.OK, $"{action}: {response.StatusCode}");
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
        builder.Database += "_revdecisions";
        return builder.ConnectionString;
    }

    private sealed class CountingStore : ITenantPublicationDecisionStore
    {
        private int _calls;
        public int Calls => _calls;
        public Guid LastTenant { get; private set; }

        public Task<IReadOnlyList<TenantPublicationDecisionModel>?> ListAsync(
            Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            LastTenant = tenantId;
            return Task.FromResult<IReadOnlyList<TenantPublicationDecisionModel>?>(null);
        }
    }

    private sealed class ApiFactory(string? connectionString = null, ITenantPublicationDecisionStore? store = null)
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
