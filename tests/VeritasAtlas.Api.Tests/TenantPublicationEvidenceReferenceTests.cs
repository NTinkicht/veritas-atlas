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
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-16 gap 1, slice 1 (#509): tenant-scoped, append-only evidence references of a publication revision. Role and
/// body refusals are proven before the store is touched; binding, replay, policy immutability, Draft-only, cross-tenant
/// refusal, audit and the database guards run against real PostgreSQL when <c>VERITAS_TEST_POSTGRES</c> is set (own
/// <c>*_pubevidence</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantPublicationEvidenceReferenceTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Revisions = "/api/v1/tenant-publication-revisions";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly string Digest = new('a', 64);
    private static readonly string SomeRef = "ev1:" + new string('c', 64);

    private static string Token(string? subject, string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign(subject, [role], [tenant.ToString("D")]);

    private static Task<HttpResponseMessage> Send(HttpClient c, HttpMethod m, string path, string bearer, object? body = null) =>
        TenantInvestigationEvidenceItemTests.Send(c, m, path, bearer, body);

    private static string Refs(Guid id) => $"{Revisions}/{id}/evidence-references";

    [TestMethod]
    public async Task RefusedCallersAndBadBodiesNeverReachTheStore()
    {
        var store = new CountingStore();
        using var factory = new ApiFactory(store: store);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");
        var id = Guid.NewGuid();
        var body = new { evidenceRef = SomeRef };

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["operator"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["operator"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["operator", "reviewer"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign(null, ["operator"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("a\u0001b", ["operator"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["intruder"], [a]),
                     Token("s", "admin", TenantA),
                 })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Get })
            {
                using var response = await Send(client, method, Refs(id), bearer, method == HttpMethod.Post ? body : null);
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, method.Method);
            }
        }

        // Only an author may write; reviewer and publisher may read but never bind evidence.
        foreach (var role in new[] { "reviewer", "publisher" })
        {
            using var response = await Send(client, HttpMethod.Post, Refs(id), Token("s", role, TenantA), body);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, role);
        }

        using var anonymous = await client.GetAsync(Refs(id));
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var author = Token("synthetic-author", "operator", TenantA);
        foreach (var bad in new object?[]
                 {
                     null, new { }, new { evidenceRef = "" }, new { evidenceRef = "ev2:" + new string('c', 64) },
                     new { evidenceRef = "ev1:" + new string('C', 64) }, new { evidenceRef = "ev1:" + new string('c', 63) },
                     new { evidenceRef = SomeRef + "\n" }, new { evidenceRef = SomeRef, historicalTimeContextPreserved = true },
                 })
        {
            using var response = await Send(client, HttpMethod.Post, Refs(id), author, bad);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, JsonSerializer.Serialize(bad));
        }

        Assert.AreEqual(0, store.Calls, "a refused caller or invalid body must never reach the store");

        // Positive control: tenant and actor come from the token, never from the query string.
        using var ok = await Send(client, HttpMethod.Post, $"{Refs(id)}?tenant={TenantB}&actor=spoofed", author, body);
        Assert.AreEqual(HttpStatusCode.Created, ok.StatusCode);
        Assert.AreEqual((TenantA, "synthetic-author"), store.Added.Single());
        Assert.IsTrue(store.LastInput!.FreshnessRequired, "freshness is required unless the author explicitly relaxes it");
    }

    [TestMethod]
    public async Task EvidenceBindingRunsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var id = await CreateDraftAsync(client, author);

        // Evidence that exists only in another tenant is indistinguishable from unknown evidence.
        string evidenceRef;
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            var foreignVerification = await TenantInvestigationEvidenceItemTests.SeedVerifiedAsync(db, TenantB, "foreign");
            evidenceRef = (await db.TenantEvidenceVerifications.AsNoTracking().SingleAsync(x => x.Id == foreignVerification)).ParentEvidenceRef;
        }

        using var crossTenant = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef });
        using var unknown = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef = SomeRef });
        Assert.AreEqual(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
        StringAssert.Contains(await crossTenant.Content.ReadAsStringAsync(), "evidence_not_found");
        Assert.AreEqual(0, await RowCountAsync(cs));

        // Positive control: the same reference verified in the caller's own tenant binds.
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            await TenantInvestigationEvidenceItemTests.SeedVerifiedAsync(db, TenantA, "own");
        }

        using var first = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef });
        Assert.AreEqual(HttpStatusCode.Created, first.StatusCode);
        var firstJson = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(evidenceRef, firstJson.GetProperty("evidenceRef").GetString());
        Assert.IsTrue(firstJson.GetProperty("freshnessRequired").GetBoolean());
        Assert.AreEqual("synthetic-author", firstJson.GetProperty("addedBy").GetString());

        // Idempotent retry: no second row, no second audit event. A different policy for the same reference is refused.
        using var replay = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef });
        Assert.AreEqual(HttpStatusCode.OK, replay.StatusCode);
        using var changed = await Send(client, HttpMethod.Post, Refs(id), author,
            new { evidenceRef, freshnessRequired = false });
        Assert.AreEqual(HttpStatusCode.Conflict, changed.StatusCode);
        StringAssert.Contains(await changed.Content.ReadAsStringAsync(), "evidence_policy_conflict");
        Assert.AreEqual(1, await RowCountAsync(cs));
        Assert.AreEqual(1, await AuditCountAsync(cs));

        // Every lifecycle role reads the binding; another tenant sees an unknown revision for both verbs.
        foreach (var role in new[] { "operator", "analyst", "reviewer", "publisher" })
        {
            using var list = await Send(client, HttpMethod.Get, Refs(id), Token("synthetic-" + role, role, TenantA));
            Assert.AreEqual(HttpStatusCode.OK, list.StatusCode, role);
            Assert.AreEqual(1, (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("evidenceReferences").GetArrayLength(), role);
        }

        var foreign = Token("synthetic-author", "operator", TenantB);
        using var foreignGet = await Send(client, HttpMethod.Get, Refs(id), foreign);
        using var foreignPost = await Send(client, HttpMethod.Post, Refs(id), foreign, new { evidenceRef });
        Assert.AreEqual(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, foreignPost.StatusCode);
        StringAssert.Contains(await foreignPost.Content.ReadAsStringAsync(), "publication_revision_not_found");
        Assert.AreEqual(1, await RowCountAsync(cs));

        // The audit event names the actor and revision but never the reference.
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            var audit = await db.TenantAuditEvents.SingleAsync(x => x.Action == EfTenantPublicationEvidenceStore.AddedAction);
            Assert.AreEqual((TenantA, id.ToString("D"), "synthetic-author"), (audit.TenantId, audit.EntityId, audit.ActorSubject));
            Assert.IsFalse((audit.EventKey + audit.Action + audit.EntityId + audit.ActorSubject).Contains(evidenceRef));
        }

        // Once the revision leaves Draft no new reference is accepted, even a verified one of the same tenant
        // (a replay of an existing binding stays idempotent).
        var other = "ev1:" + new string('d', 64);
        await SeedFakeVerificationAsync(cs, TenantA, other);
        using var beforeSubmit = await Send(client, HttpMethod.Post, Refs(await CreateDraftAsync(client, author)), author, new { evidenceRef = other });
        Assert.AreEqual(HttpStatusCode.Created, beforeSubmit.StatusCode, "positive control: a Draft accepts the same reference");
        await TransitionAsync(client, author, id, "Submit", 0);
        using var late = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef = other });
        Assert.AreEqual(HttpStatusCode.Conflict, late.StatusCode);
        StringAssert.Contains(await late.Content.ReadAsStringAsync(), "revision_not_draft");
        using var lateReplay = await Send(client, HttpMethod.Post, Refs(id), author, new { evidenceRef });
        Assert.AreEqual(HttpStatusCode.OK, lateReplay.StatusCode);
        Assert.AreEqual(2, await RowCountAsync(cs));
    }

    [TestMethod]
    public async Task DatabaseRefusesCrossTenantNonDraftAndMutatedBindingsOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var draft = await CreateDraftAsync(client, author);
        var submitted = await CreateDraftAsync(client, author);
        await TransitionAsync(client, author, submitted, "Submit", 0);

        string ownRef;
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            var verification = await TenantInvestigationEvidenceItemTests.SeedVerifiedAsync(db, TenantA, "own");
            ownRef = (await db.TenantEvidenceVerifications.AsNoTracking().SingleAsync(x => x.Id == verification)).ParentEvidenceRef;
        }

        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();

        async Task<PostgresException> Fail(string sql, Guid tenant, Guid revision, string evidenceRef)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("t", tenant);
            command.Parameters.AddWithValue("r", revision);
            command.Parameters.AddWithValue("e", evidenceRef);
            return await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }

        const string insert = "INSERT INTO tenant_publication_revision_evidence " +
            "(tenant_id, revision_id, evidence_ref, freshness_required, historical_evidence_allowed, " +
            "historical_time_context_preserved, added_by_subject, created_at_utc) VALUES (@t, @r, @e, true, false, false, 'a', now())";
        Assert.AreEqual("23514", (await Fail(insert, TenantB, draft, ownRef)).SqlState, "revision of another tenant (guard runs before the composite FK)");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, draft, SomeRef)).SqlState, "evidence unknown to the tenant");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, submitted, ownRef)).SqlState, "revision no longer a draft");
        Assert.AreEqual("23514", (await Fail(insert, TenantA, draft, "ev1:XYZ")).SqlState, "malformed reference");

        // Positive control: the same insert is accepted for the Draft with the tenant's own verified reference.
        await using (var ok = new NpgsqlCommand(insert, connection))
        {
            ok.Parameters.AddWithValue("t", TenantA);
            ok.Parameters.AddWithValue("r", draft);
            ok.Parameters.AddWithValue("e", ownRef);
            Assert.AreEqual(1, await ok.ExecuteNonQueryAsync());
        }

        Assert.AreEqual("55000", (await Fail("UPDATE tenant_publication_revision_evidence SET freshness_required = false WHERE tenant_id = @t AND revision_id = @r AND evidence_ref = @e", TenantA, draft, ownRef)).SqlState);
        Assert.AreEqual("55000", (await Fail("DELETE FROM tenant_publication_revision_evidence WHERE tenant_id = @t AND revision_id = @r AND evidence_ref = @e", TenantA, draft, ownRef)).SqlState);
        Assert.AreEqual("55000", (await Fail("TRUNCATE tenant_publication_revision_evidence", TenantA, draft, ownRef)).SqlState);
        Assert.AreEqual(1, await RowCountAsync(cs));
    }

    [TestMethod]
    public async Task ConcurrentSubmitDuringBindingYieldsNotDraftNotAServerErrorOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();
        var author = Token("synthetic-author", "operator", TenantA);
        var raced = await CreateDraftAsync(client, author);
        var control = await CreateDraftAsync(client, author);
        string evidenceRef;
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            var verification = await TenantInvestigationEvidenceItemTests.SeedVerifiedAsync(db, TenantA, "own");
            evidenceRef = (await db.TenantEvidenceVerifications.AsNoTracking().SingleAsync(x => x.Id == verification)).ParentEvidenceRef;
        }

        var input = new PublicationEvidenceReferenceInput(evidenceRef, true, false, false);

        // Positive control: with no concurrent Submit the same call binds.
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            var ok = await new EfTenantPublicationEvidenceStore(db, TimeProvider.System).AddAsync(TenantA, control, input, "a", default);
            Assert.AreEqual(PublicationEvidenceAddOutcome.Added, ok.Outcome);
        }

        // A Submit holds the revision row (uncommitted) while the bind starts, then commits.
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var submit = new NpgsqlCommand(
            "UPDATE tenant_publication_revisions SET state = 'Submitted', version = 1, last_operation_id = 'race-op', last_action = 'Submit' WHERE tenant_id = @t AND id = @r;" +
            "INSERT INTO tenant_publication_transitions (tenant_id, revision_id, version, operation_id, action, from_state, to_state, actor_id, actor_role, occurred_at_utc) " +
            "VALUES (@t, @r, 1, 'race-op', 'Submit', 'Draft', 'Submitted', 'a', 'Analyst', now())", connection, tx))
        {
            submit.Parameters.AddWithValue("t", TenantA);
            submit.Parameters.AddWithValue("r", raced);
            await submit.ExecuteNonQueryAsync();
        }

        await using var db2 = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        var pending = new EfTenantPublicationEvidenceStore(db2, TimeProvider.System).AddAsync(TenantA, raced, input, "a", default);
        await Task.Delay(500);
        await tx.CommitAsync();
        var result = await pending;
        Assert.AreEqual(PublicationEvidenceAddOutcome.NotDraft, result.Outcome);
        Assert.AreEqual(1, await RowCountAsync(cs), "only the control binding exists");
    }

    private static async Task SeedFakeVerificationAsync(string cs, Guid tenant, string evidenceRef)
    {
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        db.TenantEvidenceVerifications.Add(new TenantEvidenceVerification
        {
            TenantId = tenant, Id = Guid.NewGuid(), ParseRunId = Guid.NewGuid(), RawRetrievalId = Guid.NewGuid(),
            AttestationId = Guid.NewGuid(), ParentEvidenceRef = evidenceRef, CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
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

    private static async Task<int> RowCountAsync(string cs)
    {
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        return await db.TenantPublicationRevisionEvidence.CountAsync();
    }

    private static async Task<int> AuditCountAsync(string cs)
    {
        await using var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        return await db.TenantAuditEvents.CountAsync(x => x.Action == EfTenantPublicationEvidenceStore.AddedAction);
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
        builder.Database += "_pubevidence";
        return builder.ConnectionString;
    }

    /// <summary>Store double that counts calls and records the accepted caller and input.</summary>
    private sealed class CountingStore : ITenantPublicationEvidenceStore
    {
        private int _calls;
        public int Calls => _calls;
        public PublicationEvidenceReferenceInput? LastInput { get; private set; }
        public List<(Guid Tenant, string Actor)> Added { get; } = [];

        public Task<PublicationEvidenceAddResult> AddAsync(
            Guid tenantId, Guid revisionId, PublicationEvidenceReferenceInput input, string actor, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Added.Add((tenantId, actor));
            LastInput = input;
            return Task.FromResult(new PublicationEvidenceAddResult(
                PublicationEvidenceAddOutcome.Added,
                new PublicationEvidenceReferenceModel(
                    input.EvidenceRef, input.FreshnessRequired, input.HistoricalEvidenceAllowed,
                    input.HistoricalTimeContextPreserved, actor, DateTime.UtcNow)));
        }

        public Task<IReadOnlyList<PublicationEvidenceReferenceModel>?> ListAsync(
            Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<IReadOnlyList<PublicationEvidenceReferenceModel>?>(null);
        }
    }

    private sealed class ApiFactory(string? connectionString = null, ITenantPublicationEvidenceStore? store = null)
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
