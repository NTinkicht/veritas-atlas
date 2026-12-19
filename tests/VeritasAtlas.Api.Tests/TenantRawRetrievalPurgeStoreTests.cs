using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-18 slice 1 (#554): audited purge of raw retrieval bytes. SYNTHETIC data only. The database tests run against a
/// real PostgreSQL when <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_purge</c> database) and are inconclusive otherwise.
/// </summary>
[TestClass]
public sealed class TenantRawRetrievalPurgeStoreTests
{
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");
    private const string Actor = "synthetic-admin";
    private static readonly DateTime Elapsed = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Future = new(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [TestMethod]
    public async Task InvalidInputIsRefusedBeforeTheDatabaseIsTouched()
    {
        var store = new EfTenantRawRetrievalPurgeStore(null!, TimeProvider.System);
        var id = Guid.NewGuid();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.PurgeAsync(Guid.Empty, id, "op", Actor, CancellationToken.None));
        foreach (var op in new[] { "", "  ", "a\nb", new string('x', 101) })
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.PurgeAsync(TenantA, id, op, Actor, CancellationToken.None), op);
        foreach (var actor in new[] { "", " ", "a\nb", new string('x', TenantAuditEventLimits.MaxSubjectLength + 1) })
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.PurgeAsync(TenantA, id, "op", actor, CancellationToken.None), actor);
    }

    [TestMethod]
    public async Task AllowedPurgeRedactsBytesKeepsDigestAndWritesExactlyOneAuditEvent()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var id = await SeedAsync(db, TenantA, "a", attest: true, window: Elapsed);
        var before = await ReadAsync(cs, id);
        Assert.IsNotNull(before.Bytes, "precondition");

        var store = new EfTenantRawRetrievalPurgeStore(db, TimeProvider.System);
        var result = await store.PurgeAsync(TenantA, id, "op-1", Actor, CancellationToken.None);
        Assert.AreEqual((RawRetrievalPurgeOutcome.Purged, (string?)null), (result.Outcome, result.DenialCode));

        var after = await ReadAsync(cs, id);
        Assert.IsNull(after.Bytes);
        Assert.IsNotNull(after.PurgedAt);
        Assert.AreEqual((before.Sha, before.Length), (after.Sha, after.Length), "digest and length are provenance and stay");
        Assert.AreEqual(1, await PurgedAuditCountAsync(cs), "exactly one audit event");
        var events = await new EfTenantAuditEventStore(db, TimeProvider.System).ListAsync(TenantA, "raw_retrieval", id.ToString("D"), CancellationToken.None);
        var purged = events.Single(e => e.Action == "retention.purged");
        Assert.AreEqual(Actor, purged.ActorSubject);

        var replay = await store.PurgeAsync(TenantA, id, "op-1", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.Replayed, replay.Outcome);
        var other = await store.PurgeAsync(TenantA, id, "op-2", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.AlreadyPurged, other.Outcome);
        Assert.AreEqual(1, await PurgedAuditCountAsync(cs), "replays and repeats write nothing");
    }

    [TestMethod]
    public async Task EveryDenialWritesNothingAndKeepsTheBytes()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var store = new EfTenantRawRetrievalPurgeStore(db, TimeProvider.System);

        var noWindow = await SeedAsync(db, TenantA, "no-window", attest: true, window: null);
        var notElapsed = await SeedAsync(db, TenantA, "not-elapsed", attest: true, window: Future);
        var hold = await SeedAsync(db, TenantA, "hold", attest: true, window: Elapsed, legalHold: true);
        var noAudit = await SeedAsync(db, TenantA, "no-attestation", attest: false, window: Elapsed);
        var referenced = await SeedAsync(db, TenantA, "referenced", attest: true, window: Elapsed);
        var run = await new EfEvidenceParseService(db, TimeProvider.System)
            .ParseAsync(TenantA, referenced, Actor, CancellationToken.None);
        Assert.IsNotNull(run.Run, "a parse run (even a failed one) is a live reference");

        var cases = new (Guid Id, string Code, string Name)[]
        {
            (noWindow, RetentionDenials.RetentionNotElapsed, "no window recorded"),
            (notElapsed, RetentionDenials.RetentionNotElapsed, "window not elapsed"),
            (hold, RetentionDenials.LegalHold, "legal hold"),
            (noAudit, RetentionDenials.AuditMissing, "no attestation"),
            (referenced, RetentionDenials.LiveReference, "live parse run"),
        };
        foreach (var c in cases)
        {
            var result = await store.PurgeAsync(TenantA, c.Id, "op-" + c.Name, Actor, CancellationToken.None);
            Assert.AreEqual((RawRetrievalPurgeOutcome.Denied, c.Code), (result.Outcome, result.DenialCode), c.Name);
            var row = await ReadAsync(cs, c.Id);
            Assert.IsNotNull(row.Bytes, c.Name);
            Assert.IsNull(row.PurgedAt, c.Name);
        }

        var foreign = await store.PurgeAsync(TenantB, noWindow, "op-foreign", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.NotFound, foreign.Outcome, "another tenant sees not_found");
        var unknown = await store.PurgeAsync(TenantA, Guid.NewGuid(), "op-unknown", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.NotFound, unknown.Outcome);
        Assert.IsNotNull((await ReadAsync(cs, noWindow)).Bytes);
        Assert.AreEqual(0, await PurgedAuditCountAsync(cs), "no denial writes an audit event");
    }

    [TestMethod]
    public async Task AFailedAuditWriteRollsBackTheRedaction()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var id = await SeedAsync(db, TenantA, "a", attest: true, window: Elapsed);
        // A pre-existing event under the key the purge will use makes the audit insert fail after the redaction ran.
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = TenantA, Id = Guid.NewGuid(), EventKey = $"retention.purged:{id:D}:op-fail",
            Action = "synthetic.collision", EntityType = "raw_retrieval", EntityId = id.ToString("D"),
            ActorSubject = Actor, OccurredAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var store = new EfTenantRawRetrievalPurgeStore(db, TimeProvider.System);
        var failed = await store.PurgeAsync(TenantA, id, "op-fail", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.Conflict, failed.Outcome);
        var row = await ReadAsync(cs, id);
        Assert.IsNotNull(row.Bytes, "the redaction rolled back with the failed audit write");
        Assert.IsNull(row.PurgedAt);
        Assert.AreEqual(0, await PurgedAuditCountAsync(cs));

        var ok = await store.PurgeAsync(TenantA, id, "op-ok", Actor, CancellationToken.None);
        Assert.AreEqual(RawRetrievalPurgeOutcome.Purged, ok.Outcome, "positive control: a clean operation id purges");
    }

    [TestMethod]
    public async Task TheTriggerAdmitsOnlyTheSinglePurgeTransition()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var id = await SeedAsync(db, TenantA, "a", attest: false, window: null);
        var other = await SeedAsync(db, TenantA, "b", attest: false, window: null);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();

        async Task<string?> Run(string sql)
        {
            try
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                await cmd.ExecuteNonQueryAsync();
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
        }

        string Where(Guid g) => $" WHERE tenant_id = '{TenantA}' AND id = '{g}'";
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET final_uri = 'https://x.test/y'" + Where(id)));
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET raw_bytes = '\\x00'::bytea" + Where(id)), "bytes cannot be swapped");
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET purged_at_utc = now()" + Where(id)), "marker without clearing bytes");
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET raw_bytes = NULL, purged_at_utc = now(), final_uri = 'https://x.test/y'" + Where(id)), "purge plus another change");
        Assert.AreEqual("55000", await Run("DELETE FROM tenant_raw_retrievals" + Where(id)));
        Assert.AreEqual("55000", await Run("TRUNCATE tenant_raw_retrievals CASCADE"));
        Assert.IsNotNull((await ReadAsync(cs, id)).Bytes, "every refusal left the row intact");

        Assert.IsNull(await Run("UPDATE tenant_raw_retrievals SET raw_bytes = NULL, purged_at_utc = now()" + Where(id)), "positive control: the one allowed transition");
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET purged_at_utc = now() + interval '1 day'" + Where(id)), "purged once only");
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET raw_bytes = '\\x00'::bytea, purged_at_utc = NULL" + Where(id)), "no un-purge");
        Assert.AreEqual("55000", await Run("UPDATE tenant_raw_retrievals SET raw_bytes = NULL" + Where(other)), "clearing bytes without the marker");
        Assert.IsNotNull((await ReadAsync(cs, other)).Bytes);
    }

    [TestMethod]
    public async Task ParseRunsAndRetentionAppendsSerialiseWithAPurgeInFlight()
    {
        if (Database() is not { } cs) return;
        await ResetAsync(cs);
        await using var db = new VeritasAtlasDbContext(Options(cs));
        var purged = await SeedAsync(db, TenantA, "p", attest: true, window: Elapsed);
        var held = await SeedAsync(db, TenantA, "h", attest: true, window: Elapsed);

        string ParseSql(Guid id) =>
            "INSERT INTO tenant_parse_runs (tenant_id, id, raw_retrieval_id, run_key, parser_name, parser_version, outcome, failure_class, started_at_utc, created_at_utc) " +
            $"VALUES ('{TenantA}', '{Guid.NewGuid()}', '{id}', 'k-{Guid.NewGuid():N}', 'uk-legislation', '1', 'failed', 'malformed', now(), now())";

        async Task<NpgsqlConnection> OpenAsync()
        {
            var c = new NpgsqlConnection(cs);
            await c.OpenAsync();
            return c;
        }

        static async Task<string?> Exec(NpgsqlConnection c, string sql)
        {
            try
            {
                await using var cmd = new NpgsqlCommand(sql, c);
                await cmd.ExecuteNonQueryAsync();
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
        }

        // 1. A parse run racing a purge: the insert waits for the purge, then is refused because the bytes are gone.
        await using (var purger = await OpenAsync())
        await using (var parser = await OpenAsync())
        {
            await using var tx = await purger.BeginTransactionAsync();
            Assert.IsNull(await Exec(purger, $"SELECT 1 FROM tenant_raw_retrievals WHERE id = '{purged}' FOR UPDATE"));
            Assert.IsNull(await Exec(purger, $"UPDATE tenant_raw_retrievals SET raw_bytes = NULL, purged_at_utc = now() WHERE id = '{purged}'"));
            var racing = Exec(parser, ParseSql(purged));
            await Task.Delay(500);
            Assert.IsFalse(racing.IsCompleted, "the parse insert waits for the purge transaction");
            await tx.CommitAsync();
            Assert.AreEqual("23514", await racing, "refused once the purge won");
        }

        // 2. Positive control: a parse run against an unpurged retrieval is accepted.
        await using (var parser = await OpenAsync())
            Assert.IsNull(await Exec(parser, ParseSql(held)));

        // 3. A retention append racing a purge: the append holds a shared lock until it commits, so the purge
        // (FOR UPDATE) waits for it and then reads the new hold instead of stale facts.
        var target = await SeedAsync(db, TenantA, "t", attest: true, window: Elapsed);
        await using (var appender = await OpenAsync())
        await using (var purger = await OpenAsync())
        {
            await using var tx = await appender.BeginTransactionAsync();
            Assert.IsNull(await Exec(appender,
                "INSERT INTO tenant_raw_retrieval_retention_records (tenant_id, raw_retrieval_id, version, actor_subject, created_at_utc, legal_hold, retain_until_utc) " +
                $"VALUES ('{TenantA}', '{target}', 2, 'synthetic-admin', now(), true, '2020-01-01T00:00:00Z')"));
            var lockAttempt = Exec(purger, $"SELECT 1 FROM tenant_raw_retrievals WHERE id = '{target}' FOR UPDATE");
            await Task.Delay(500);
            Assert.IsFalse(lockAttempt.IsCompleted, "the purge lock waits for the uncommitted retention append");
            await tx.CommitAsync();
            Assert.IsNull(await lockAttempt);
        }

        var store = new EfTenantRawRetrievalPurgeStore(db, TimeProvider.System);
        var result = await store.PurgeAsync(TenantA, target, "op-hold", Actor, CancellationToken.None);
        Assert.AreEqual((RawRetrievalPurgeOutcome.Denied, RetentionDenials.LegalHold), (result.Outcome, result.DenialCode),
            "the committed hold is seen by the gate");
        Assert.IsNotNull((await ReadAsync(cs, target)).Bytes);
    }

    internal sealed record Row(byte[]? Bytes, DateTime? PurgedAt, string Sha, long Length);

    internal static async Task<Row> ReadAsync(string cs, Guid id)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT raw_bytes, purged_at_utc, content_sha256, byte_length FROM tenant_raw_retrievals WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.IsTrue(await r.ReadAsync());
        return new(r.IsDBNull(0) ? null : (byte[])r[0], r.IsDBNull(1) ? null : r.GetDateTime(1), r.GetString(2), r.GetInt64(3));
    }

    internal static async Task<long> PurgedAuditCountAsync(string cs)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM tenant_audit_events WHERE action = 'retention.purged'", conn);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    internal static async Task<Guid> SeedAsync(
        VeritasAtlasDbContext db, Guid tenant, string key, bool attest, DateTime? window, bool legalHold = false)
    {
        var at = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
        var source = await new EfTenantSourceRegistry(db, TimeProvider.System)
            .CreateAsync(tenant, "https://example.test/" + key, "synthetic-seeder", CancellationToken.None);
        var recorded = await new EfTenantRawRetrievalLedger(db, TimeProvider.System).RecordAsync(
            tenant,
            new RawRetrievalInput(source!.Id, key, "https://www.legislation.gov.uk/synthetic/act/1/data.xml", at, Encoding.UTF8.GetBytes("<doc>" + key + "</doc>")),
            "synthetic-seeder", CancellationToken.None);
        Assert.AreEqual(RawRetrievalRecordOutcome.Recorded, recorded.Outcome);
        var id = recorded.Record!.Id;
        if (attest)
        {
            var a = await new EfTenantRetrievalAttestationLedger(db, TimeProvider.System).RecordAsync(
                tenant,
                new RetrievalAttestationInput(
                    id, "k-" + key, "synthetic-retriever", "synthetic-publisher", PublisherBindingMechanism.SourceRegistry,
                    "registry-entry-1", SourceAuthenticationResult.Authenticated, "gb-uk", AttestedSourceType.Statute, at.AddMinutes(5)),
                "synthetic-seeder", CancellationToken.None);
            Assert.AreEqual(RetrievalAttestationRecordOutcome.Recorded, a.Outcome);
        }

        if (window is not null || legalHold)
        {
            var r = await new EfTenantRetentionRecordStore(db, TimeProvider.System)
                .AppendAsync(tenant, id, legalHold, window, "synthetic-seeder", CancellationToken.None);
            Assert.AreEqual(RetentionRecordAppendOutcome.Appended, r.Outcome);
        }

        return id;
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
        builder.Database += "_purge";
        return builder.ConnectionString;
    }

    internal static DbContextOptions<VeritasAtlasDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options;

    internal static async Task ResetAsync(string connectionString)
    {
        await using var db = new VeritasAtlasDbContext(Options(connectionString));
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }
}
