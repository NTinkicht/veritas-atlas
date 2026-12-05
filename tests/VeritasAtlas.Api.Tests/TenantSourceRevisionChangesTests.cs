using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
/// VER-P1-03: admin-only list of sources whose newest two retrievals differ in digest. Refusals are proven before
/// the store is touched (with a positive control); detection and tenant isolation run against real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_revchanges</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantSourceRevisionChangesTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-raw-retrievals/revision-changes";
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
    public async Task ListsOnlyChangedSourcesOfTheTokenTenantWithDigestsOnlyOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();

        using var empty = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        Assert.AreEqual(0, (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());

        var changed = Guid.Parse("c0000000-0000-4000-8000-000000000001");
        var unchanged = Guid.Parse("c0000000-0000-4000-8000-000000000002");
        var baseline = Guid.Parse("c0000000-0000-4000-8000-000000000003");
        var revertedToSame = Guid.Parse("c0000000-0000-4000-8000-000000000004");
        var otherTenantChanged = Guid.Parse("c0000000-0000-4000-8000-000000000005");
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            // Raw retrievals reference a source entry through a foreign key; the reset-per-test database seeds
            // rows directly with those checks off.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            db.TenantRawRetrievals.AddRange(
                Row(TenantA, changed, "v1", 1), Row(TenantA, changed, "v2", 2),
                Row(TenantA, unchanged, "same", 1), Row(TenantA, unchanged, "same", 2),
                Row(TenantA, baseline, "only", 1),
                // Older change, then the two newest agree: the alert is suppressed.
                Row(TenantA, revertedToSame, "old", 1), Row(TenantA, revertedToSame, "new", 2), Row(TenantA, revertedToSame, "new", 3),
                Row(TenantB, otherTenantChanged, "x1", 1), Row(TenantB, otherTenantChanged, "x2", 2));
            await db.SaveChangesAsync();
        }

        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, json.GetArrayLength(), "only the source whose newest two digests differ is listed");
        var item = json[0];
        Assert.AreEqual(changed, item.GetProperty("sourceId").GetGuid());
        Assert.AreEqual(Sha("v2"), item.GetProperty("latestSha256").GetString());
        Assert.AreEqual(Sha("v1"), item.GetProperty("previousSha256").GetString());
        Assert.AreEqual(1, item.GetProperty("digestTransitions").GetInt32());
        CollectionAssert.AreEquivalent(
            new[] { "sourceId", "latestRetrievalId", "latestSha256", "previousRetrievalId", "previousSha256", "digestTransitions" },
            item.EnumerateObject().Select(p => p.Name).ToArray());

        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantB));
        var otherJson = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, otherJson.GetArrayLength());
        Assert.AreEqual(otherTenantChanged, otherJson[0].GetProperty("sourceId").GetGuid());

        // Digests and ids only: no URI, idempotency key or bytes in the body.
        var text = await (await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("admin", TenantA)))
            .Content.ReadAsStringAsync();
        Assert.IsFalse(text.Contains("example.invalid") || text.Contains("retrieval-key"), text);
    }

    private const string AffectedRoute = Route + "/affected-evidence";

    [TestMethod]
    public async Task OnlyASingleAdminOfTheTokenTenantReachesTheAffectedEvidenceStore()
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
            using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, AffectedRoute, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(AffectedRoute);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, store.Calls, "a refused caller must never reach the store");

        using var ok = await TenantInvestigationEvidenceItemTests.Send(
            client, HttpMethod.Get, $"{AffectedRoute}?tenant={TenantB}", Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
        Assert.AreEqual(1, store.Calls);
        Assert.AreEqual(TenantA, store.Tenants.Single());
    }

    [TestMethod]
    public async Task ListsOnlySupersededEvidenceOfTheTokenTenantWithIdsOnlyOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();

        var changed = Guid.Parse("c0000000-0000-4000-8000-000000000011");
        var unchanged = Guid.Parse("c0000000-0000-4000-8000-000000000012");
        var otherTenantChanged = Guid.Parse("c0000000-0000-4000-8000-000000000013");
        var investigation = Guid.Parse("d0000000-0000-4000-8000-000000000001");
        var v1 = Row(TenantA, changed, "v1", 1);
        var v2 = Row(TenantA, changed, "v2", 2);
        var s1 = Row(TenantA, unchanged, "same", 1);
        var s2 = Row(TenantA, unchanged, "same", 2);
        var x1 = Row(TenantB, otherTenantChanged, "x1", 1);
        var x2 = Row(TenantB, otherTenantChanged, "x2", 2);
        var stale = Guid.Parse("e0000000-0000-4000-8000-000000000001");
        var current = Guid.Parse("e0000000-0000-4000-8000-000000000002");
        var onUnchanged = Guid.Parse("e0000000-0000-4000-8000-000000000003");
        var otherTenant = Guid.Parse("e0000000-0000-4000-8000-000000000004");
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            db.TenantRawRetrievals.AddRange(v1, v2, s1, s2, x1, x2);
            db.TenantEvidenceVerifications.AddRange(
                Verification(TenantA, stale, v1.Id), Verification(TenantA, current, v2.Id),
                Verification(TenantA, onUnchanged, s1.Id), Verification(TenantB, otherTenant, x1.Id));
            db.TenantInvestigationEvidenceItems.AddRange(
                Item(TenantA, Guid.Parse("f0000000-0000-4000-8000-000000000001"), investigation, stale),
                Item(TenantA, Guid.Parse("f0000000-0000-4000-8000-000000000002"), investigation, current),
                Item(TenantA, Guid.Parse("f0000000-0000-4000-8000-000000000003"), investigation, onUnchanged),
                Item(TenantB, Guid.Parse("f0000000-0000-4000-8000-000000000004"), investigation, otherTenant));
            await db.SaveChangesAsync();
        }

        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, AffectedRoute, Token("admin", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(text).RootElement;
        Assert.AreEqual(1, json.GetArrayLength(), "only evidence on a superseded retrieval of a changed source is listed");
        var item = json[0];
        Assert.AreEqual(Guid.Parse("f0000000-0000-4000-8000-000000000001"), item.GetProperty("evidenceItemId").GetGuid());
        Assert.AreEqual(investigation, item.GetProperty("investigationId").GetGuid());
        Assert.AreEqual(changed, item.GetProperty("sourceId").GetGuid());
        Assert.AreEqual(v1.Id, item.GetProperty("basisRetrievalId").GetGuid());
        Assert.AreEqual(v2.Id, item.GetProperty("latestRetrievalId").GetGuid());
        CollectionAssert.AreEquivalent(
            new[] { "investigationId", "evidenceItemId", "sourceId", "basisRetrievalId", "latestRetrievalId" },
            item.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.IsFalse(text.Contains("synthetic-note") || text.Contains("example.invalid") || text.Contains("collector"), text);

        // Positive control for isolation: the other tenant sees only its own superseded item.
        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, AffectedRoute, Token("admin", TenantB));
        var otherJson = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, otherJson.GetArrayLength());
        Assert.AreEqual(Guid.Parse("f0000000-0000-4000-8000-000000000004"), otherJson[0].GetProperty("evidenceItemId").GetGuid());

        // Read-only: nothing was written.
        await using var check = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        Assert.AreEqual(4, await check.TenantInvestigationEvidenceItems.CountAsync());
        Assert.AreEqual(6, await check.TenantRawRetrievals.CountAsync());
    }

    [TestMethod]
    public async Task AffectedEvidenceIsFoundOnSourcesBeyondTheChangedSourcePageAndReadsOneSnapshotOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);

        // 101 changed sources (one more than the page size); qualifying evidence exists only on the last by id.
        var investigation = Guid.Parse("d0000000-0000-4000-8000-000000000002");
        await using (var seed = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            await seed.Database.OpenConnectionAsync();
            await seed.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
            for (var i = 1; i <= 101; i++)
            {
                var source = Guid.Parse($"c1000000-0000-4000-8000-{i:D12}");
                var old = Row(TenantA, source, "old" + i, 1);
                seed.TenantRawRetrievals.AddRange(old, Row(TenantA, source, "new" + i, 2));
                if (i != 101) continue;
                var verification = Guid.Parse("e1000000-0000-4000-8000-000000000001");
                seed.TenantEvidenceVerifications.Add(Verification(TenantA, verification, old.Id));
                seed.TenantInvestigationEvidenceItems.Add(
                    Item(TenantA, Guid.Parse("f1000000-0000-4000-8000-000000000001"), investigation, verification));
            }

            await seed.SaveChangesAsync();
        }

        var probe = new IsolationProbe();
        var options = new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(cs).AddInterceptors(probe).Options;
        await using var db = new VeritasAtlasDbContext(options);
        var store = new VeritasAtlas.Infrastructure.Services.EfTenantSourceRevisionChangeStore(db);
        var items = await store.ListAffectedEvidenceAsync(TenantA, 100, 200, CancellationToken.None);

        Assert.AreEqual(1, items.Count, "evidence on a source past the first 100 changed sources must still be listed");
        Assert.AreEqual(Guid.Parse("c1000000-0000-4000-8000-000000000101"), items[0].SourceId);
        Assert.IsTrue(probe.Commands > 2, "the scan and the evidence reads were observed");
        Assert.AreEqual(0, probe.Unpinned, "every read must run in one repeatable-read snapshot");
    }

    private sealed class IsolationProbe : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public int Commands { get; private set; }
        public int Unpinned { get; private set; }

        public override System.Data.Common.DbDataReader ReaderExecuted(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(System.Data.Common.DbCommand command)
        {
            Commands++;
            if (command.Transaction?.IsolationLevel != System.Data.IsolationLevel.RepeatableRead) Unpinned++;
        }
    }

    private static TenantEvidenceVerification Verification(Guid tenant, Guid id, Guid retrieval) => new()
    {
        TenantId = tenant, Id = id, ParseRunId = Guid.NewGuid(), RawRetrievalId = retrieval, AttestationId = Guid.NewGuid(),
        ParentEvidenceRef = "ev1:" + new string('a', 64), CreatedAtUtc = DateTime.UtcNow
    };

    private static TenantInvestigationEvidenceItem Item(Guid tenant, Guid id, Guid investigation, Guid verification) => new()
    {
        TenantId = tenant, Id = id, InvestigationId = investigation, EvidenceVerificationId = verification,
        Note = "synthetic-note", CollectedBySubject = "synthetic-collector", CreatedAtUtc = DateTime.UtcNow
    };

    private static string Sha(string content) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static TenantRawRetrieval Row(Guid tenant, Guid source, string content, int day)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var at = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc);
        return new TenantRawRetrieval
        {
            TenantId = tenant,
            Id = Guid.NewGuid(),
            SourceEntryId = source,
            IdempotencyKey = "retrieval-key-" + Guid.NewGuid().ToString("N"),
            FinalUri = "https://example.invalid/synthetic",
            RawBytes = bytes,
            ContentSha256 = Sha(content),
            ByteLength = bytes.Length,
            RetrievedAtUtc = at,
            CreatedAtUtc = at
        };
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
        builder.Database += "_revchanges";
        return builder.ConnectionString;
    }

    private sealed class CountingStore : ITenantSourceRevisionChangeStore
    {
        private int _calls;
        public int Calls => _calls;
        public List<Guid> Tenants { get; } = [];

        public Task<IReadOnlyList<ChangedSourceRevision>> ListChangedAsync(
            Guid tenantId, int maxSources, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult<IReadOnlyList<ChangedSourceRevision>>([]);
        }

        public Task<IReadOnlyList<AffectedEvidenceItem>> ListAffectedEvidenceAsync(
            Guid tenantId, int maxChangedSources, int maxItems, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult<IReadOnlyList<AffectedEvidenceItem>>([]);
        }
    }

    private sealed class ApiFactory(string? connectionString = null, ITenantSourceRevisionChangeStore? store = null)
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
