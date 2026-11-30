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
using VeritasAtlas.Api.Controllers;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-02 slice 4: tracked dispute and resolution of an editorial decision. Refusals and body validation
/// are proven before the store is touched; open, replay, key conflict, decision/tenant isolation, resolution
/// rules, the concurrent double resolve and the database guards run against real PostgreSQL when
/// <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_revdisputes</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantPublicationDisputeTests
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

    private static string Disputes(Guid id) => $"{Revisions}/{id}/disputes";

    private static string Resolve(Guid id, Guid dispute) => $"{Disputes(id)}/{dispute}/resolve";

    [TestMethod]
    public async Task RefusedCallersAndBadBodiesNeverReachTheStore()
    {
        var store = new CountingStore();
        using var factory = new ApiFactory(store: store);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");
        var id = Guid.NewGuid();
        var open = new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "synthetic reason" };

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["publisher", "reviewer"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign(null, ["reviewer"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("a\u0001b", ["reviewer"], [a]),
                     Token("s", "intruder", TenantA),
                     Token("s", "admin", TenantA),
                 })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Get })
            {
                using var response = await Send(client, method, Disputes(id), bearer, method == HttpMethod.Post ? open : null);
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, method.Method);
            }

            using var resolve = await Send(client, HttpMethod.Post, Resolve(id, Guid.NewGuid()), bearer, new { note = "synthetic note" });
            Assert.AreEqual(HttpStatusCode.Forbidden, resolve.StatusCode);
        }

        // Operator and analyst may open and read but never resolve; the refusal names the role, not the body.
        foreach (var role in new[] { "operator", "analyst" })
        {
            using var response = await Send(client, HttpMethod.Post, Resolve(id, Guid.NewGuid()),
                Token("synthetic-" + role, role, TenantA), new { note = "synthetic note" });
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, role);
            StringAssert.Contains(await response.Content.ReadAsStringAsync(), LifecycleDenials.RoleNotPermitted);
        }

        using var anonymous = await client.GetAsync(Disputes(id));
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var reviewer = Token("synthetic-reviewer", "reviewer", TenantA);
        foreach (var bad in new object?[]
                 {
                     null, new { }, new { decisionVersion = 1, reason = "x" }, new { clientKey = Guid.Empty, decisionVersion = 1, reason = "x" },
                     new { clientKey = Guid.NewGuid(), reason = "x" }, new { clientKey = Guid.NewGuid(), decisionVersion = 0, reason = "x" },
                     new { clientKey = Guid.NewGuid(), decisionVersion = -1, reason = "x" }, new { clientKey = Guid.NewGuid(), decisionVersion = 1 },
                     new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "   " },
                     new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "bad\u0007text" },
                     new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = new string('c', 2001) }
                 })
        {
            using var response = await Send(client, HttpMethod.Post, Disputes(id), reviewer, bad);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, JsonSerializer.Serialize(bad));
        }

        foreach (var bad in new object?[] { null, new { }, new { note = "" }, new { note = "bad\u0007" }, new { note = new string('c', 2001) } })
        {
            using var response = await Send(client, HttpMethod.Post, Resolve(id, Guid.NewGuid()), reviewer, bad);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, JsonSerializer.Serialize(bad));
        }

        Assert.AreEqual(0, store.Calls, "a refused caller or invalid body must never reach the store");

        // Positive controls: tenant and actor come from the token, never the query string.
        using var ok = await Send(client, HttpMethod.Post, $"{Disputes(id)}?tenant={TenantB}&actor=spoofed", reviewer, open);
        Assert.AreEqual(HttpStatusCode.Created, ok.StatusCode);
        Assert.AreEqual((TenantA, "synthetic-reviewer"), store.Opened.Single());
        using var resolved = await Send(client, HttpMethod.Post, Resolve(id, Guid.NewGuid()),
            Token("synthetic-publisher", "publisher", TenantA), new { note = "  settled  " });
        Assert.AreEqual(HttpStatusCode.OK, resolved.StatusCode);
        Assert.AreEqual(("synthetic-publisher", "settled"), store.Resolved.Single());
    }

    [TestMethod]
    public void PublicReaderNeitherReadsNorExposesDisputes()
    {
        var publicTypes = typeof(PublicPublicationsController).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(PublicPublicationsController).Namespace && t.Name.Contains("PublicPublication", StringComparison.Ordinal))
            .ToList();
        Assert.IsTrue(publicTypes.Count > 0);
        foreach (var type in publicTypes)
        {
            Assert.IsFalse(
                type.GetConstructors().SelectMany(c => c.GetParameters()).Any(p => p.ParameterType == typeof(ITenantPublicationDisputeStore)),
                type.Name);
            Assert.IsFalse(type.GetProperties().Any(p => p.Name.Contains("Dispute", StringComparison.OrdinalIgnoreCase)), type.Name);
        }
    }

    [TestMethod]
    public async Task DisputeLifecycleRunsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var rita = Token("rita", "reviewer", TenantA);
        var id = await CreateDraftAsync(client, author);
        var other = await CreateDraftAsync(client, author);
        await TransitionAsync(client, author, id, "Submit", 0);
        await TransitionAsync(client, rita, id, "Approve", 1);
        await TransitionAsync(client, author, other, "Submit", 0);

        using var empty = await Send(client, HttpMethod.Get, Disputes(id), author);
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        Assert.AreEqual(0, (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("disputes").GetArrayLength());

        var key = Guid.NewGuid();
        var open = new { clientKey = key, decisionVersion = 2, reason = "The approval ignored the second source." };
        using var created = await Send(client, HttpMethod.Post, Disputes(id), author, open);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var json = await created.Content.ReadFromJsonAsync<JsonElement>();
        var disputeId = json.GetProperty("id").GetGuid();
        Assert.AreEqual("Open", json.GetProperty("status").GetString());
        Assert.AreEqual("synthetic-author", json.GetProperty("openedBy").GetString());
        Assert.AreEqual(2, json.GetProperty("decisionVersion").GetInt64());
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("resolvedBy").ValueKind);

        // Exact public shape of a dispute.
        CollectionAssert.AreEquivalent(
            new[] { "id", "revisionId", "clientKey", "decisionVersion", "status", "openedBy", "reason", "openedAtUtc", "resolvedBy", "resolutionNote", "resolvedAtUtc" },
            json.EnumerateObject().Select(p => p.Name).ToArray());

        // Replay returns the same dispute with no second row or audit event; a changed body or decision conflicts.
        using var replay = await Send(client, HttpMethod.Post, Disputes(id), author, open);
        Assert.AreEqual(HttpStatusCode.OK, replay.StatusCode);
        Assert.AreEqual(disputeId, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.AreEqual(1, await AuditCountAsync(cs, EfTenantPublicationDisputeStore.OpenedAction));
        using var otherBody = await Send(client, HttpMethod.Post, Disputes(id), author, new { clientKey = key, decisionVersion = 2, reason = "Different." });
        using var otherDecision = await Send(client, HttpMethod.Post, Disputes(id), author, new { clientKey = key, decisionVersion = 1, reason = open.reason });
        Assert.AreEqual(HttpStatusCode.Conflict, otherBody.StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, otherDecision.StatusCode);
        StringAssert.Contains(await otherBody.Content.ReadAsStringAsync(), "dispute_key_conflict");

        // A decision that does not exist on this revision (version 3 here; version 2 exists only on the other one) is a 404.
        using var noDecision = await Send(client, HttpMethod.Post, Disputes(id), author,
            new { clientKey = Guid.NewGuid(), decisionVersion = 3, reason = "x" });
        Assert.AreEqual(HttpStatusCode.NotFound, noDecision.StatusCode);
        StringAssert.Contains(await noDecision.Content.ReadAsStringAsync(), "publication_decision_not_found");

        // Tenant isolation: another tenant sees an unknown revision for every verb and writes nothing.
        var foreign = Token("synthetic-reviewer", "reviewer", TenantB);
        using var foreignGet = await Send(client, HttpMethod.Get, Disputes(id), foreign);
        using var foreignPost = await Send(client, HttpMethod.Post, Disputes(id), foreign,
            new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "intrusion" });
        using var foreignResolve = await Send(client, HttpMethod.Post, Resolve(id, disputeId), foreign, new { note = "intrusion" });
        using var unknownRevision = await Send(client, HttpMethod.Post, Disputes(Guid.NewGuid()), author,
            new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "x" });
        Assert.AreEqual(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, foreignPost.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, foreignResolve.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownRevision.StatusCode);

        // The dispute belongs to its revision: resolving it through the other revision is a 404.
        using var wrongRevision = await Send(client, HttpMethod.Post, Resolve(other, disputeId), rita, new { note = "wrong revision" });
        using var unknownDispute = await Send(client, HttpMethod.Post, Resolve(id, Guid.NewGuid()), rita, new { note = "unknown" });
        Assert.AreEqual(HttpStatusCode.NotFound, wrongRevision.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownDispute.StatusCode);

        // The opener cannot resolve their own dispute, and the refusal is for exactly that reason.
        using var openerResolve = await Send(client, HttpMethod.Post, Resolve(id, disputeId), Token("synthetic-author", "reviewer", TenantA),
            new { note = "self resolution" });
        Assert.AreEqual(HttpStatusCode.Conflict, openerResolve.StatusCode);
        StringAssert.Contains(await openerResolve.Content.ReadAsStringAsync(), "resolver_is_opener");
        using var stillOpen = await Send(client, HttpMethod.Get, Disputes(id), author);
        Assert.AreEqual("Open", (await stillOpen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("disputes")[0].GetProperty("status").GetString());
        Assert.AreEqual(0, await AuditCountAsync(cs, EfTenantPublicationDisputeStore.ResolvedAction));

        // Positive control: a different reviewer resolves it, and it stays resolved exactly once.
        using var resolved = await Send(client, HttpMethod.Post, Resolve(id, disputeId), rita, new { note = "Second source added." });
        Assert.AreEqual(HttpStatusCode.OK, resolved.StatusCode);
        var resolvedJson = await resolved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("Resolved", resolvedJson.GetProperty("status").GetString());
        Assert.AreEqual("rita", resolvedJson.GetProperty("resolvedBy").GetString());
        Assert.AreEqual("Second source added.", resolvedJson.GetProperty("resolutionNote").GetString());
        using var again = await Send(client, HttpMethod.Post, Resolve(id, disputeId), Token("sam", "publisher", TenantA), new { note = "again" });
        Assert.AreEqual(HttpStatusCode.Conflict, again.StatusCode);
        StringAssert.Contains(await again.Content.ReadAsStringAsync(), "dispute_already_resolved");
        Assert.AreEqual(1, await AuditCountAsync(cs, EfTenantPublicationDisputeStore.ResolvedAction));

        // Every lifecycle role reads the same history; audit events never carry the text.
        foreach (var role in new[] { "operator", "analyst", "reviewer", "publisher" })
        {
            using var list = await Send(client, HttpMethod.Get, Disputes(id), Token("synthetic-" + role, role, TenantA));
            Assert.AreEqual(HttpStatusCode.OK, list.StatusCode, role);
            var items = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("disputes");
            Assert.AreEqual(1, items.GetArrayLength());
            Assert.AreEqual("Resolved", items[0].GetProperty("status").GetString());
        }

        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        var events = await db.TenantAuditEvents.Where(x => x.Action.StartsWith("publication.dispute_")).ToListAsync();
        Assert.AreEqual(2, events.Count);
        Assert.IsTrue(events.All(e => e.EntityId == id.ToString("D") && e.TenantId == TenantA));
        Assert.IsFalse(events.Any(e => (e.EventKey + e.Action + e.EntityId + e.ActorSubject).Contains("second source", StringComparison.OrdinalIgnoreCase)));

        // Lifecycle is untouched: the revision still shows its two transitions.
        using var decisions = await Send(client, HttpMethod.Get, $"{Revisions}/{id}/decisions", author);
        Assert.AreEqual(2, (await decisions.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decisions").GetArrayLength());
    }

    [TestMethod]
    public async Task ConcurrentDoubleResolveYieldsExactlyOneResolutionOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var id = await CreateDraftAsync(client, author);
        await TransitionAsync(client, author, id, "Submit", 0);
        using var created = await Send(client, HttpMethod.Post, Disputes(id), author,
            new { clientKey = Guid.NewGuid(), decisionVersion = 1, reason = "race" });
        var disputeId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var tasks = Enumerable.Range(0, 6).Select(i => Task.Run(async () =>
        {
            using var response = await Send(client, HttpMethod.Post, Resolve(id, disputeId),
                Token("resolver-" + i, i % 2 == 0 ? "reviewer" : "publisher", TenantA), new { note = "resolution " + i });
            return response.StatusCode;
        })).ToArray();
        var codes = await Task.WhenAll(tasks);
        Assert.AreEqual(1, codes.Count(c => c == HttpStatusCode.OK), string.Join(",", codes));
        Assert.AreEqual(5, codes.Count(c => c == HttpStatusCode.Conflict), string.Join(",", codes));
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        var row = await db.TenantPublicationDisputes.AsNoTracking().SingleAsync();
        Assert.IsNotNull(row.ResolvedAtUtc);
        Assert.AreEqual(1, await AuditCountAsync(cs, EfTenantPublicationDisputeStore.ResolvedAction));
    }

    [TestMethod]
    public async Task DatabaseRefusesCrossTenantUnknownDecisionAndIllegalMutationsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var id = await CreateDraftAsync(client, author);
        await TransitionAsync(client, author, id, "Submit", 0);
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();

        async Task<PostgresException> Fail(string sql, Guid tenant, long version, string text, string? subject = null)
        {
            await using var command = Command(sql, tenant, version, text, subject);
            return await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }

        NpgsqlCommand Command(string sql, Guid tenant, long version, string text, string? subject = null)
        {
            var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("t", tenant);
            command.Parameters.AddWithValue("r", id);
            command.Parameters.AddWithValue("v", version);
            command.Parameters.AddWithValue("b", text);
            command.Parameters.AddWithValue("s", subject ?? "rita");
            return command;
        }

        const string insert = "INSERT INTO tenant_publication_disputes " +
            "(tenant_id, id, revision_id, client_key, decision_version, opened_by_subject, reason, opened_at_utc) " +
            "VALUES (@t, gen_random_uuid(), @r, gen_random_uuid(), @v, 'rita', @b, now())";
        Assert.AreEqual("23514", (await Fail(insert, TenantB, 1, "x")).SqlState, "revision of another tenant");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, 9, "x")).SqlState, "decision that does not exist");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, 0, "x")).SqlState, "non-positive decision version");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, 1, "bad\u0007text")).SqlState, "control character");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, 1, "   ")).SqlState, "blank reason");
        Assert.AreEqual("22001", (await Fail(insert, TenantA, 1, new string('c', 2001))).SqlState, "over-long reason");

        await using (var ok = Command(insert, TenantA, 1, "kept"))
        {
            Assert.AreEqual(1, await ok.ExecuteNonQueryAsync());
        }

        const string where = " WHERE tenant_id = @t AND revision_id = @r";
        Assert.AreEqual("55000", (await Fail("UPDATE tenant_publication_disputes SET reason = @b" + where, TenantA, 1, "edited")).SqlState, "edit text");
        Assert.AreEqual("55000", (await Fail("UPDATE tenant_publication_disputes SET decision_version = 1, resolved_by_subject = 'sam', resolution_note = @b, resolved_at_utc = now(), reason = 'x'" + where, TenantA, 1, "n")).SqlState, "resolve while editing another column");
        Assert.AreEqual("23514", (await Fail("UPDATE tenant_publication_disputes SET resolved_by_subject = @s, resolution_note = @b, resolved_at_utc = now()" + where, TenantA, 1, "n", "rita")).SqlState, "resolver equals opener");
        Assert.AreEqual("23514", (await Fail("UPDATE tenant_publication_disputes SET resolved_by_subject = 'sam', resolved_at_utc = now()" + where, TenantA, 1, "n")).SqlState, "resolution without a note");
        Assert.AreEqual("55000", (await Fail("DELETE FROM tenant_publication_disputes" + where, TenantA, 1, "n")).SqlState);
        Assert.AreEqual("55000", (await Fail("TRUNCATE tenant_publication_disputes", TenantA, 1, "n")).SqlState);

        // Positive control: the one legal update succeeds, then the resolved row is frozen.
        await using (var resolve = Command("UPDATE tenant_publication_disputes SET resolved_by_subject = 'sam', resolution_note = @b, resolved_at_utc = now()" + where, TenantA, 1, "done"))
        {
            Assert.AreEqual(1, await resolve.ExecuteNonQueryAsync());
        }

        Assert.AreEqual("55000", (await Fail("UPDATE tenant_publication_disputes SET resolution_note = @b" + where, TenantA, 1, "rewritten")).SqlState);
    }

    private static async Task<Guid> CreateDraftAsync(HttpClient client, string author)
    {
        using var created = await Send(client, HttpMethod.Post, Revisions, author,
            new { contentDigest = Digest, policyPermitsPublicDisplay = true });
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task TransitionAsync(HttpClient client, string bearer, Guid id, string action, long version)
    {
        using var response = await Send(client, HttpMethod.Post, $"{Revisions}/{id}/transitions", bearer,
            new { action, expectedVersion = version, operationId = $"op-{action}-{id:N}" });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, action);
    }

    private static async Task<int> AuditCountAsync(string cs, string action)
    {
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        return await db.TenantAuditEvents.CountAsync(x => x.Action == action);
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
        builder.Database += "_revdisputes";
        return builder.ConnectionString;
    }

    /// <summary>Store double that counts calls and records the accepted callers.</summary>
    private sealed class CountingStore : ITenantPublicationDisputeStore
    {
        private int _calls;
        public int Calls => _calls;
        public List<(Guid Tenant, string Actor)> Opened { get; } = [];
        public List<(string Actor, string Note)> Resolved { get; } = [];

        public Task<DisputeOpenResult> OpenAsync(
            Guid tenantId, Guid revisionId, Guid clientKey, long decisionVersion, string reason, string opener,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Opened.Add((tenantId, opener));
            return Task.FromResult(new DisputeOpenResult(DisputeOpenOutcome.Created,
                new TenantPublicationDisputeModel(Guid.NewGuid(), revisionId, clientKey, decisionVersion, opener, reason, DateTime.UtcNow, null, null, null)));
        }

        public Task<DisputeResolveResult> ResolveAsync(
            Guid tenantId, Guid revisionId, Guid disputeId, string note, string resolver, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Resolved.Add((resolver, note));
            return Task.FromResult(new DisputeResolveResult(DisputeResolveOutcome.Resolved,
                new TenantPublicationDisputeModel(disputeId, revisionId, Guid.NewGuid(), 1, "opener", "reason", DateTime.UtcNow, resolver, note, DateTime.UtcNow)));
        }

        public Task<IReadOnlyList<TenantPublicationDisputeModel>?> ListAsync(
            Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<IReadOnlyList<TenantPublicationDisputeModel>?>(null);
        }
    }

    private sealed class ApiFactory(string? connectionString = null, ITenantPublicationDisputeStore? store = null)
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
