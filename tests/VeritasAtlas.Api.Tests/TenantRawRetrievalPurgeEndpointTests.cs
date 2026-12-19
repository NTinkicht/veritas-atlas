using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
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
/// VER-P0-18 gap 1 slice 2 (#559): admin-only <c>POST .../purge</c>. SYNTHETIC data only. The guard tests use a recording
/// purge-store double; the real-PostgreSQL test runs when <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_purgeapi</c> database).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TenantRawRetrievalPurgeEndpointTests
{
    private const string SigningSecret = "retention-purge-endpoint-test-only-key-not-for-production-0559";
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private static readonly Regex Leaks = new("ev1:|secret-|rawBytes|raw_bytes|idempotency|eventKey|<doc>");

    private static string Path(Guid id) => $"/api/v1/tenant-raw-retrievals/{id}/purge";

    [TestMethod]
    public async Task EveryNonAdminCallerIsRefusedBeforeTheStoreAndAdminIsThePositiveControl()
    {
        var store = new RecordingStore();
        using var factory = new ApiFactory(store);
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<JwtTokenService>();
        var tenant = new[] { TenantA.ToString("D") };
        var body = new { operationId = "op-1" };

        foreach (var bearer in new[]
                 {
                     tokens.CreateToken("synthetic-op", "operator", TenantA).Token,
                     tokens.CreateToken("synthetic-rev", "reviewer", TenantA).Token,
                     tokens.CreateToken("synthetic-pub", "publisher", TenantA).Token,
                     Sign("synthetic-none", [], tenant),
                     Sign("synthetic-two", ["admin", "operator"], tenant),
                     Sign("synthetic-admin", ["admin"], ["not-a-uuid"]),
                     Sign("synthetic-admin", ["admin"], [TenantA.ToString("D"), TenantB.ToString("D")]),
                     Sign(null, ["admin"], tenant),
                 })
        {
            using var response = await Post(client, Path(Guid.NewGuid()), bearer, body);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var anonymous = await client.PostAsJsonAsync(Path(Guid.NewGuid()), body);
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(0, store.Calls.Count, "a refused caller never reaches the store");

        var id = Guid.NewGuid();
        using var admin = await Post(client, Path(id), Sign("synthetic-admin", ["admin"], tenant), body);
        Assert.AreEqual(HttpStatusCode.OK, admin.StatusCode, "positive control: the admin reaches the store");
        Assert.AreEqual(1, store.Calls.Count);
        Assert.AreEqual((TenantA, id, "op-1", "synthetic-admin"), store.Calls[0]);
    }

    [TestMethod]
    public async Task MissingOrUnusableOperationIdIsA400BeforeTheStore()
    {
        var store = new RecordingStore();
        using var factory = new ApiFactory(store);
        using var client = factory.CreateClient();
        var admin = Sign("synthetic-admin", ["admin"], [TenantA.ToString("D")]);

        foreach (var body in new object?[]
                 {
                     null, new { }, new { operationId = (string?)null }, new { operationId = "" }, new { operationId = "   " },
                     new { operationId = "a\nb" }, new { operationId = new string('x', 101) },
                 })
        {
            using var response = await Post(client, Path(Guid.NewGuid()), admin, body);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, JsonSerializer.Serialize(body));
        }

        Assert.AreEqual(0, store.Calls.Count);
        using var ok = await Post(client, Path(Guid.NewGuid()), admin, new { operationId = new string('x', 100) });
        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode, "positive control: a 100 character id is accepted");
        Assert.AreEqual(1, store.Calls.Count);
    }

    [TestMethod]
    public async Task EmptyForeignAndUnknownRetrievalsAreTheIdentical404()
    {
        var known = Guid.NewGuid();
        var store = new RecordingStore { Known = (TenantA, known) };
        using var factory = new ApiFactory(store);
        using var client = factory.CreateClient();
        var adminA = Sign("synthetic-admin-a", ["admin"], [TenantA.ToString("D")]);
        var adminB = Sign("synthetic-admin-b", ["admin"], [TenantB.ToString("D")]);
        var body = new { operationId = "op-1" };

        using var empty = await Post(client, Path(Guid.Empty), adminA, body);
        using var foreign = await Post(client, Path(known), adminB, body);
        using var unknown = await Post(client, Path(Guid.NewGuid()), adminA, body);
        foreach (var r in new[] { empty, foreign, unknown }) Assert.AreEqual(HttpStatusCode.NotFound, r.StatusCode);
        Assert.AreEqual(await unknown.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        Assert.AreEqual(await unknown.Content.ReadAsStringAsync(), await empty.Content.ReadAsStringAsync());
        Assert.AreEqual(0, store.Calls.Count(c => c.Id == Guid.Empty), "the empty id never reaches the store");

        using var own = await Post(client, Path(known), adminA, body);
        Assert.AreEqual(HttpStatusCode.OK, own.StatusCode, "positive control: the owning tenant purges it");
    }

    [TestMethod]
    public async Task EveryStoreOutcomeMapsToItsStatusWithoutLeakingBytesKeysOrReferences()
    {
        var store = new RecordingStore();
        using var factory = new ApiFactory(store);
        using var client = factory.CreateClient();
        var admin = Sign("synthetic-admin", ["admin"], [TenantA.ToString("D")]);

        async Task<(HttpStatusCode Status, JsonElement Json)> Call(RawRetrievalPurgeOutcome outcome, string? code = null)
        {
            store.Result = new RawRetrievalPurgeResult(outcome, code);
            using var r = await Post(client, Path(Guid.NewGuid()), admin, new { operationId = "op-" + outcome });
            var text = await r.Content.ReadAsStringAsync();
            StringAssert.DoesNotMatch(text, Leaks);
            return (r.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
        }

        var purged = await Call(RawRetrievalPurgeOutcome.Purged);
        Assert.AreEqual((HttpStatusCode.OK, "purged", false), (purged.Status, purged.Json.GetProperty("outcome").GetString(), purged.Json.GetProperty("replayed").GetBoolean()));
        var replayed = await Call(RawRetrievalPurgeOutcome.Replayed);
        Assert.AreEqual((HttpStatusCode.OK, "purged", true), (replayed.Status, replayed.Json.GetProperty("outcome").GetString(), replayed.Json.GetProperty("replayed").GetBoolean()));

        foreach (var code in new[] { RetentionDenials.LegalHold, RetentionDenials.LiveReference, RetentionDenials.AuditMissing, RetentionDenials.RetentionNotElapsed })
        {
            var denied = await Call(RawRetrievalPurgeOutcome.Denied, code);
            Assert.AreEqual((HttpStatusCode.Conflict, "denied", code), (denied.Status, denied.Json.GetProperty("outcome").GetString(), denied.Json.GetProperty("denialCode").GetString()));
        }

        var already = await Call(RawRetrievalPurgeOutcome.AlreadyPurged);
        Assert.AreEqual((HttpStatusCode.Conflict, "already_purged"), (already.Status, already.Json.GetProperty("code").GetString()));
        var conflict = await Call(RawRetrievalPurgeOutcome.Conflict);
        Assert.AreEqual((HttpStatusCode.Conflict, "purge_conflict"), (conflict.Status, conflict.Json.GetProperty("code").GetString()));
        var notFound = await Call(RawRetrievalPurgeOutcome.NotFound);
        Assert.AreEqual((HttpStatusCode.NotFound, "retrieval_not_found"), (notFound.Status, notFound.Json.GetProperty("code").GetString()));
    }

    [TestMethod]
    public async Task OverRealPostgresADenialLeavesBytesAndAuditUnchangedThenAnAllowedPurgeRedactsOnce()
    {
        if (Database() is not { } cs) return;
        await TenantRawRetrievalPurgeStoreTests.ResetAsync(cs);
        Guid held, allowed;
        await using (var seed = new VeritasAtlasDbContext(TenantRawRetrievalPurgeStoreTests.Options(cs)))
        {
            var elapsed = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            held = await TenantRawRetrievalPurgeStoreTests.SeedAsync(seed, TenantA, "held", attest: true, window: elapsed, legalHold: true);
            allowed = await TenantRawRetrievalPurgeStoreTests.SeedAsync(seed, TenantA, "allowed", attest: true, window: elapsed);
        }

        using var factory = new ApiFactory(null, cs);
        using var client = factory.CreateClient();
        var admin = Sign("synthetic-admin", ["admin"], [TenantA.ToString("D")]);

        using var denied = await Post(client, Path(held), admin, new { operationId = "op-held" });
        var deniedText = await denied.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.Conflict, denied.StatusCode, deniedText);
        Assert.AreEqual(RetentionDenials.LegalHold, JsonDocument.Parse(deniedText).RootElement.GetProperty("denialCode").GetString());
        StringAssert.DoesNotMatch(deniedText, Leaks);
        Assert.IsNotNull((await TenantRawRetrievalPurgeStoreTests.ReadAsync(cs, held)).Bytes, "a denial keeps the bytes");
        Assert.AreEqual(0, await TenantRawRetrievalPurgeStoreTests.PurgedAuditCountAsync(cs), "a denial writes no audit event");

        using var foreign = await Post(client, Path(allowed), Sign("synthetic-admin-b", ["admin"], [TenantB.ToString("D")]), new { operationId = "op-foreign" });
        Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.IsNotNull((await TenantRawRetrievalPurgeStoreTests.ReadAsync(cs, allowed)).Bytes, "another tenant's admin cannot purge it");

        using var purged = await Post(client, Path(allowed), admin, new { operationId = "op-allowed" });
        var purgedText = await purged.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, purged.StatusCode, purgedText);
        StringAssert.DoesNotMatch(purgedText, Leaks);
        var row = await TenantRawRetrievalPurgeStoreTests.ReadAsync(cs, allowed);
        Assert.IsNull(row.Bytes);
        Assert.IsNotNull(row.PurgedAt);
        Assert.AreEqual(1, await TenantRawRetrievalPurgeStoreTests.PurgedAuditCountAsync(cs));

        using var replay = await Post(client, Path(allowed), admin, new { operationId = "op-allowed" });
        Assert.AreEqual(HttpStatusCode.OK, replay.StatusCode);
        Assert.IsTrue(JsonDocument.Parse(await replay.Content.ReadAsStringAsync()).RootElement.GetProperty("replayed").GetBoolean());
        using var other = await Post(client, Path(allowed), admin, new { operationId = "op-other" });
        Assert.AreEqual(HttpStatusCode.Conflict, other.StatusCode);
        Assert.AreEqual(1, await TenantRawRetrievalPurgeStoreTests.PurgedAuditCountAsync(cs), "replays and repeats write nothing");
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
        builder.Database += "_purgeapi";
        return builder.ConnectionString;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string bearer, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client.SendAsync(request);
    }

    private static string Sign(string? name, string[] roles, string[] tenants)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")) };
        if (name is not null) claims.Add(new Claim(ClaimTypes.Name, name));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        claims.AddRange(tenants.Select(t => new Claim(TenantClaim.Type, t)));
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: RuntimeSecurity.DefaultJwtIssuer,
            audience: RuntimeSecurity.DefaultJwtAudience,
            claims: claims,
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningSecret)),
                SecurityAlgorithms.HmacSha256)));
    }

    private sealed class RecordingStore : ITenantRawRetrievalPurgeStore
    {
        public List<(Guid Tenant, Guid Id, string Operation, string Actor)> Calls { get; } = [];
        public (Guid Tenant, Guid Id)? Known { get; init; }
        public RawRetrievalPurgeResult Result { get; set; } = new(RawRetrievalPurgeOutcome.Purged, null);

        public Task<RawRetrievalPurgeResult> PurgeAsync(
            Guid tenantId, Guid rawRetrievalId, string operationId, string actorSubject, CancellationToken cancellationToken)
        {
            Calls.Add((tenantId, rawRetrievalId, operationId, actorSubject));
            var hit = Known is null || Known == (tenantId, rawRetrievalId);
            return Task.FromResult(hit ? Result : new RawRetrievalPurgeResult(RawRetrievalPurgeOutcome.NotFound, null));
        }
    }

    private sealed class ApiFactory(RecordingStore? store, string? postgres = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Auth:Jwt:Secret", SigningSecret);
            builder.UseSetting("Auth:Bootstrap:Username", "synthetic-bootstrap-operator");
            builder.UseSetting("Auth:Bootstrap:Password", "synthetic-bootstrap-password-not-real-0559");
            builder.UseSetting("ConnectionStrings:DefaultConnection",
                postgres ?? "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IAccessTokenRevocationStore>(new InMemoryAccessTokenRevocationStore());
                if (store is not null) services.AddSingleton<ITenantRawRetrievalPurgeStore>(store);
                else if (postgres is not null)
                    services.AddScoped<ITenantRawRetrievalPurgeStore>(_ => new EfTenantRawRetrievalPurgeStore(
                        new VeritasAtlasDbContext(TenantRawRetrievalPurgeStoreTests.Options(postgres)), TimeProvider.System));
            });
        }
    }
}
