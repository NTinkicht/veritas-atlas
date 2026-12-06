using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using VeritasAtlas.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P1-06 slice 1: tenant-scoped quality counts over publication revisions. Refusals are proven before the
/// store is touched (with a positive control); counts, the stale-published rule and tenant isolation run against
/// real PostgreSQL when <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_quality</c> database). Fixtures are SYNTHETIC.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantQualitySummaryTests
{
    private const string SigningSecret = "evidence-items-test-only-key-not-for-production-001";
    private const string Route = "/api/v1/tenant-quality/publications";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly string Digest = new('a', 64);

    private static string Token(string role, Guid tenant) =>
        TenantInvestigationEvidenceItemTests.Sign("synthetic-" + role, [role], [tenant.ToString("D")]);

    [TestMethod]
    public async Task RefusedCallersNeverReachTheStoreAndTheTenantComesFromTheToken()
    {
        var store = new CountingStore();
        using var factory = new ApiFactory(store: store);
        using var client = factory.CreateClient();
        var a = TenantA.ToString("D");

        foreach (var bearer in new[]
                 {
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], []),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["reviewer"], [a, TenantB.ToString("D")]),
                     TenantInvestigationEvidenceItemTests.Sign("s", [], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["publisher", "reviewer"], [a]),
                     TenantInvestigationEvidenceItemTests.Sign("s", ["intruder"], [a]),
                     Token("admin", TenantA),
                 })
        {
            using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, bearer);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.GetAsync(Route);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, store.Calls, "a refused caller must never reach the store");

        // Positive control: every lifecycle role is served, for the token tenant, never the query-string tenant.
        foreach (var role in new[] { "operator", "analyst", "reviewer", "publisher" })
        {
            using var ok = await TenantInvestigationEvidenceItemTests.Send(
                client, HttpMethod.Get, $"{Route}?tenant={TenantB}", Token(role, TenantA));
            Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode, role);
        }

        Assert.AreEqual(4, store.Calls);
        Assert.IsTrue(store.Tenants.All(t => t == TenantA));
    }

    [TestMethod]
    public async Task CountsByStateAndStalePublishedRevisionsAreTenantScopedOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);
        using var factory = new ApiFactory(cs);
        using var client = factory.CreateClient();

        using var empty = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("reviewer", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, empty.StatusCode);
        var none = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, none.GetProperty("totalRevisions").GetInt32());
        Assert.AreEqual(6, none.GetProperty("byState").EnumerateObject().Count(), "all six states are always present");

        var now = DateTime.UtcNow;
        await using (var db = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            // Rows the write path would only reach through many audited steps are seeded directly: the guard trigger and
            // the restrictive-facts CHECK are bypassed for this reset-per-test database only.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync(
                "SET session_replication_role = replica; " +
                "ALTER TABLE tenant_publication_revisions DROP CONSTRAINT IF EXISTS ck_tenant_publication_revisions_facts_restrictive");
            db.TenantPublicationRevisions.AddRange(
                Revision(TenantA, "Draft"), Revision(TenantA, "Draft"), Revision(TenantA, "Submitted"),
                Revision(TenantA, "Approved"), Revision(TenantA, "Withdrawn"),
                Revision(TenantA, "Published"),                                         // healthy
                Revision(TenantA, "Published", currency: "NonCurrent"),
                Revision(TenantA, "Published", currency: "Unknown", superseded: true),  // two causes, counted once as attention
                Revision(TenantA, "Published", expires: now.AddDays(-1)),
                Revision(TenantA, "Published", expires: now.AddDays(30)),              // not yet expired: healthy
                Revision(TenantA, "Withdrawn", currency: "NonCurrent", superseded: true), // not published: never "attention"
                Revision(TenantB, "Published", currency: "NonCurrent", superseded: true),
                Revision(TenantB, "Draft"),
                Revision(TenantA, "Published", citations: Cites(disclosure: "Sources disagree on the date.")),
                Revision(TenantA, "Published", citations: Cites(disclosure: null, second: "Sources disagree.")),
                Revision(TenantA, "Published", citations: Cites(disclosure: null)),   // null disclosure: not counted
                Revision(TenantA, "Withdrawn", citations: Cites(disclosure: "Excluded: not published.")),
                Revision(TenantB, "Published", citations: Cites(disclosure: "Other tenant.")));
            // Review queue: A has three Submitted (one already seeded above, two more here); one of the three is assigned.
            var assigned = Revision(TenantA, "Submitted");
            db.TenantPublicationRevisions.AddRange(assigned, Revision(TenantA, "Submitted"), Revision(TenantB, "Submitted"));
            db.TenantPublicationReviewerAssignments.Add(new TenantPublicationReviewerAssignment
            {
                TenantId = TenantA, RevisionId = assigned.Id, ReviewerSubject = "synthetic-reviewer",
                AssignedBy = "synthetic-publisher", AssignedAtUtc = now
            });
            db.TenantPublicationDisputes.AddRange(
                Dispute(TenantA, assigned.Id, resolved: false), Dispute(TenantA, assigned.Id, resolved: false),
                Dispute(TenantA, assigned.Id, resolved: true), Dispute(TenantB, assigned.Id, resolved: false));
            await db.SaveChangesAsync();
        }

        using var response = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("publisher", TenantA));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(17, json.GetProperty("totalRevisions").GetInt32());
        var states = json.GetProperty("byState");
        Assert.AreEqual(2, states.GetProperty("Draft").GetInt32());
        Assert.AreEqual(3, states.GetProperty("Submitted").GetInt32());
        Assert.AreEqual(0, states.GetProperty("ChangesRequested").GetInt32());
        Assert.AreEqual(1, states.GetProperty("Approved").GetInt32());
        Assert.AreEqual(8, states.GetProperty("Published").GetInt32());
        Assert.AreEqual(3, states.GetProperty("Withdrawn").GetInt32());
        Assert.AreEqual(3, json.GetProperty("publishedNeedingAttention").GetInt32());
        Assert.AreEqual(2, json.GetProperty("publishedEvidenceNotCurrent").GetInt32());
        Assert.AreEqual(1, json.GetProperty("publishedSuperseded").GetInt32());
        Assert.AreEqual(1, json.GetProperty("publishedExpired").GetInt32());
        Assert.AreEqual(2, json.GetProperty("publishedDisclosingContradiction").GetInt32(),
            "only this tenant's Published revisions with a non-null contradiction disclosure on some citation");
        Assert.AreEqual(2, json.GetProperty("submittedUnassigned").GetInt32(), "3 Submitted minus the 1 with an assigned reviewer");
        Assert.AreEqual(2, json.GetProperty("openDisputes").GetInt32(), "2 open of tenant A; the resolved one and tenant B's are excluded");

        // Tenant B sees only its own two rows.
        using var other = await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("operator", TenantB));
        var otherJson = await other.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(4, otherJson.GetProperty("totalRevisions").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("submittedUnassigned").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("openDisputes").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("publishedNeedingAttention").GetInt32());
        Assert.AreEqual(1, otherJson.GetProperty("publishedDisclosingContradiction").GetInt32());

        // The response carries counts only: no ids, authors or digests.
        var text = await (await TenantInvestigationEvidenceItemTests.Send(client, HttpMethod.Get, Route, Token("publisher", TenantA)))
            .Content.ReadAsStringAsync();
        Assert.IsFalse(text.Contains(Digest) || text.Contains("synthetic-author"), text);
    }

    [TestMethod]
    public async Task AllCountsComeFromOneSnapshotEvenWhenAPublisherCommitsMidSummaryOverRealPostgres()
    {
        if (Database() is not { } cs) return;
        await TenantInvestigationEvidenceItemTests.ResetAsync(cs);

        var stale = Revision(TenantA, "Published", currency: "NonCurrent");
        await using (var seed = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs)))
        {
            await seed.Database.OpenConnectionAsync();
            await seed.Database.ExecuteSqlRawAsync(
                "SET session_replication_role = replica; " +
                "ALTER TABLE tenant_publication_revisions DROP CONSTRAINT IF EXISTS ck_tenant_publication_revisions_facts_restrictive");
            seed.TenantPublicationRevisions.Add(stale);
            await seed.SaveChangesAsync();
        }

        // After the store's first query returns, a concurrent publisher (separate connection) withdraws the revision
        // and commits. Per-statement READ COMMITTED reads would then see Published=1 but attention=0.
        var interceptor = new ConcurrentWithdrawInterceptor(cs, stale.Id);
        var options = new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(cs).AddInterceptors(interceptor).Options;
        await using var db = new VeritasAtlasDbContext(options);
        var summary = await new EfTenantQualitySummaryStore(db)
            .GetPublicationSummaryAsync(TenantA, DateTime.UtcNow, CancellationToken.None);

        Assert.IsTrue(interceptor.Fired, "the concurrent commit must have happened mid-summary");
        Assert.AreEqual(1, summary.ByState["Published"]);
        Assert.AreEqual(0, summary.ByState["Withdrawn"]);
        Assert.AreEqual(1, summary.PublishedNeedingAttention, "attention must come from the same snapshot as byState");
        Assert.AreEqual(1, summary.PublishedEvidenceNotCurrent);

        // The commit is real: a fresh summary now reflects it consistently.
        await using var after = new VeritasAtlasDbContext(TenantInvestigationEvidenceItemTests.Options(cs));
        var fresh = await new EfTenantQualitySummaryStore(after)
            .GetPublicationSummaryAsync(TenantA, DateTime.UtcNow, CancellationToken.None);
        Assert.AreEqual(0, fresh.ByState["Published"]);
        Assert.AreEqual(1, fresh.ByState["Withdrawn"]);
        Assert.AreEqual(0, fresh.PublishedNeedingAttention);
    }

    private sealed class ConcurrentWithdrawInterceptor(string connectionString, Guid revisionId) : DbCommandInterceptor
    {
        private int _fired;
        public bool Fired => _fired == 1;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _fired, 1) == 0)
            {
                await using var other = new NpgsqlConnection(connectionString);
                await other.OpenAsync(cancellationToken);
                await using var update = new NpgsqlCommand(
                    "SET session_replication_role = replica; UPDATE tenant_publication_revisions SET state = 'Withdrawn' WHERE id = @id",
                    other);
                update.Parameters.AddWithValue("id", revisionId);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }

    private static TenantPublicationRevision Revision(
        Guid tenant, string state, string currency = "Current", bool superseded = false, DateTime? expires = null, string? citations = null) => new()
    {
        TenantId = tenant,
        Id = Guid.NewGuid(),
        AuthorId = "synthetic-author",
        ContentDigest = Digest,
        ApprovedDigest = state is "Approved" or "Published" ? Digest : null,
        PolicyPermitsPublicDisplay = true,
        State = state,
        Version = 1,
        EvidenceCurrency = currency,
        Superseded = superseded,
        ExpiresAtUtc = expires,
        PublicCitationsJson = citations
    };

    private static TenantPublicationDispute Dispute(Guid tenant, Guid revision, bool resolved) => new()
    {
        TenantId = tenant,
        Id = Guid.NewGuid(),
        RevisionId = revision,
        ClientKey = Guid.NewGuid(),
        DecisionVersion = 1,
        OpenedBySubject = "synthetic-opener",
        Reason = "synthetic reason",
        OpenedAtUtc = DateTime.UtcNow.AddHours(-2),
        ResolvedBySubject = resolved ? "synthetic-resolver" : null,
        ResolutionNote = resolved ? "synthetic note" : null,
        ResolvedAtUtc = resolved ? DateTime.UtcNow.AddHours(-1) : null
    };

    private static string Cites(string? disclosure, string? second = null)
    {
        static string One(string? d) => "{\"citationLabel\":\"[1]\",\"contradictionDisclosure\":" +
            (d is null ? "null" : System.Text.Json.JsonSerializer.Serialize(d)) + "}";
        return "[" + One(null) + (second is null ? "" : "," + One(second)) + (disclosure is null || second is not null ? "" : "," + One(disclosure)) + "]";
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
        builder.Database += "_quality";
        return builder.ConnectionString;
    }

    private sealed class CountingStore : ITenantQualitySummaryStore
    {
        private int _calls;
        public int Calls => _calls;
        public List<Guid> Tenants { get; } = [];

        public Task<TenantPublicationQualitySummary> GetPublicationSummaryAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Tenants.Add(tenantId);
            return Task.FromResult(new TenantPublicationQualitySummary(
                asOfUtc, 0, new Dictionary<string, int>(), 0, 0, 0, 0));
        }

        public Task<TenantRetrievalReliabilitySummary> GetRetrievalReliabilityAsync(
            Guid tenantId, DateTime asOfUtc, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not under test");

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
