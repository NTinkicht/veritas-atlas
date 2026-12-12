using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Infrastructure.Persistence;
using VeritasAtlas.Infrastructure.Services;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-18 residual gap 2 (#527): forward-migration rollback drill for the runbook's Rollback section
/// (<c>docs/operations/BACKUP_RESTORE_RUNBOOK.md</c>). A migrated database with tenant audit rows is
/// backed up with <c>pg_dump</c>; a transactional forward step that fails part-way must leave the
/// database exactly as it was, and a forward step that commits damage before failing is recovered by
/// restoring the last verified backup into a new database, which must reproduce the pre-migration
/// state exactly. Runs against a real PostgreSQL when <c>VERITAS_TEST_POSTGRES</c> is set and the
/// PostgreSQL client tools are on PATH; inconclusive otherwise (the CI workflow has no PostgreSQL).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ForwardMigrationRollbackDrillTests
{
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-4222-8222-222222222222");

    private const string FailedMigrationId = "29991231000000_DrillFailingForwardMigration";

    private const string History =
        "SELECT string_agg(\"MigrationId\", ',' ORDER BY \"MigrationId\") FROM \"__EFMigrationsHistory\"";

    private const string RowChecksum =
        "SELECT md5(string_agg(concat_ws('|', tenant_id, id, event_key, action, entity_type, entity_id, actor_subject, occurred_at_utc), ';' ORDER BY tenant_id, id)) FROM tenant_audit_events";

    private const string SchemaFingerprint =
        "SELECT md5(string_agg(concat_ws('|', table_name, column_name, data_type, is_nullable, column_default), ';' ORDER BY table_name, column_name)) " +
        "FROM information_schema.columns WHERE table_schema = 'public'";

    private const string TriggerFingerprint =
        "SELECT md5(string_agg(concat_ws('|', c.relname, t.tgname, t.tgenabled, pg_get_triggerdef(t.oid), pg_get_functiondef(t.tgfoid)), ';' ORDER BY c.relname, t.tgname)) " +
        "FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace " +
        "WHERE NOT t.tgisinternal AND n.nspname = 'public'";

    [TestMethod]
    public async Task FailedTransactionalForwardMigrationLeavesTheDatabaseUnchanged()
    {
        if (Databases() is not { } db) return;
        await SeedAsync(db.Source);
        var before = await SnapshotAsync(db.Source);

        await using (var connection = new NpgsqlConnection(db.Source))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            foreach (var step in new[]
                     {
                         "CREATE TABLE drill_forward_step (id integer PRIMARY KEY)",
                         "ALTER TABLE tenant_audit_events ADD COLUMN drill_note text",
                         $"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{FailedMigrationId}', '10.0.0')"
                     })
            {
                await Execute(connection, transaction, step);
            }

            // The step that fails is a backfill the append-only ledger refuses, so the failure is the
            // immutability guard itself, not an unrelated syntax or permission error.
            var error = await Assert.ThrowsExactlyAsync<PostgresException>(
                () => Execute(connection, transaction, "UPDATE tenant_audit_events SET actor_subject = 'backfilled'"));
            Assert.AreEqual("55000", error.SqlState, "the forward step must fail on the append-only guard");
            await transaction.RollbackAsync();
        }

        Assert.AreEqual(before, await SnapshotAsync(db.Source), "a failed transactional migration must leave no trace");
        Assert.AreEqual("0", await Scalar(db.Source, "SELECT count(*) FROM information_schema.tables WHERE table_name = 'drill_forward_step'"));
        await using var after = new VeritasAtlasDbContext(Options(db.Source));
        Assert.AreEqual(0, (await after.Database.GetPendingMigrationsAsync()).Count(), "the source must still be fully migrated");
    }

    [TestMethod]
    public async Task DamagingForwardMigrationIsRolledBackByRestoringTheLastVerifiedBackup()
    {
        if (Databases() is not { } db) return;
        await SeedAsync(db.Source);
        var before = await SnapshotAsync(db.Source);

        var dump = Path.Combine(Path.GetTempPath(), $"veritas-rollback-{Guid.NewGuid():N}.dump");
        try
        {
            Run("pg_dump", db.SourceBuilder, "--format=custom", "--no-owner", "--file", dump, db.SourceBuilder.Database!);

            // A forward step that is not wrapped in one transaction commits each statement: it drops a
            // guard trigger, changes the schema, rewrites history and records itself before failing.
            await using (var connection = new NpgsqlConnection(db.Source))
            {
                await connection.OpenAsync();
                foreach (var step in new[]
                         {
                             "DROP TRIGGER tr_tenant_audit_events_append_only ON tenant_audit_events",
                             "ALTER TABLE tenant_audit_events ADD COLUMN drill_note text",
                             "UPDATE tenant_audit_events SET actor_subject = 'rewritten'",
                             $"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{FailedMigrationId}', '10.0.0')"
                         })
                {
                    await Execute(connection, null, step);
                }

                var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => Execute(connection, null, "SELECT 1 / 0"));
                Assert.AreEqual("22012", error.SqlState);
            }

            // Sensitivity controls: every fingerprint detects the damage, so the equality checks on the
            // restored copy below are not vacuous.
            var damaged = await SnapshotAsync(db.Source);
            Assert.AreNotEqual(before.History, damaged.History, "history fingerprint must see the failed migration");
            Assert.AreNotEqual(before.Rows, damaged.Rows, "row checksum must see the rewritten history");
            Assert.AreNotEqual(before.Schema, damaged.Schema, "schema fingerprint must see the added column");
            Assert.AreNotEqual(before.Triggers, damaged.Triggers, "trigger fingerprint must see the dropped guard");

            await using (var admin = new NpgsqlConnection(db.Admin))
            {
                await admin.OpenAsync();
                await Execute(admin, null, $"DROP DATABASE IF EXISTS \"{db.Restored.Database}\" WITH (FORCE)");
                await Execute(admin, null, $"CREATE DATABASE \"{db.Restored.Database}\"");
            }

            Run("pg_restore", db.Restored, "--no-owner", "--exit-on-error", "--dbname", db.Restored.Database!, dump);
        }
        finally
        {
            File.Delete(dump);
        }

        var restored = db.Restored.ConnectionString;
        Assert.AreEqual(before, await SnapshotAsync(restored), "the restored copy must equal the pre-migration state");

        await using var after = new VeritasAtlasDbContext(Options(restored));
        Assert.AreEqual(0, (await after.Database.GetPendingMigrationsAsync()).Count(), "a restore must not need re-migration");
        Assert.IsFalse(
            (await after.Database.GetAppliedMigrationsAsync()).Contains(FailedMigrationId),
            "the failed migration must not be recorded as applied after rollback");

        var store = new EfTenantAuditEventStore(after, TimeProvider.System);
        Assert.AreEqual(2, (await store.ListAsync(TenantA, null, null, CancellationToken.None)).Count);
        Assert.AreEqual(1, (await store.ListAsync(TenantB, null, null, CancellationToken.None)).Count);

        var refused = await Assert.ThrowsExactlyAsync<PostgresException>(
            () => after.Database.ExecuteSqlRawAsync("UPDATE tenant_audit_events SET actor_subject = 'rewritten'"));
        Assert.AreEqual("55000", refused.SqlState, "the restored ledger must be append-only again");
        Assert.AreEqual("0", await Scalar(restored, "SELECT count(*) FROM tenant_audit_events WHERE actor_subject = 'rewritten'"));
    }

    private sealed record Snapshot(string? History, string? Rows, string? Schema, string? Triggers);

    private static async Task<Snapshot> SnapshotAsync(string connectionString) => new(
        await Scalar(connectionString, History),
        await Scalar(connectionString, RowChecksum),
        await Scalar(connectionString, SchemaFingerprint),
        await Scalar(connectionString, TriggerFingerprint));

    private static async Task SeedAsync(string connectionString)
    {
        await using (var reset = new VeritasAtlasDbContext(Options(connectionString)))
        {
            await reset.Database.EnsureDeletedAsync();
            await reset.Database.MigrateAsync();
        }

        await using var seed = new VeritasAtlasDbContext(Options(connectionString));
        var store = new EfTenantAuditEventStore(seed, TimeProvider.System);
        foreach (var (tenant, key, entity) in new[]
                 {
                     (TenantA, "evt-1", "inv-1"), (TenantA, "evt-2", "inv-2"), (TenantB, "evt-1", "inv-9")
                 })
        {
            var result = await store.AppendAsync(
                tenant, new AuditEventInput(key, "investigation.created", "investigation", entity, "analyst-7"),
                CancellationToken.None);
            Assert.AreEqual(AuditEventAppendOutcome.Appended, result.Outcome);
        }
    }

    private static (string Source, NpgsqlConnectionStringBuilder SourceBuilder, NpgsqlConnectionStringBuilder Restored, string Admin)?
        Databases()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        if (!OnPath("pg_dump") || !OnPath("pg_restore"))
        {
            Assert.Inconclusive("pg_dump and pg_restore are not on PATH.");
            return null;
        }

        var admin = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres", Pooling = false };
        var source = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        source.Database += "_rollback_src";
        var restored = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        restored.Database += "_rollback_restored";
        return (source.ConnectionString, source, restored, admin.ConnectionString);
    }

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, tool)));

    private static void Run(string tool, NpgsqlConnectionStringBuilder connection, params string[] args)
    {
        var info = new ProcessStartInfo(tool)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add("--host");
        info.ArgumentList.Add(connection.Host!);
        info.ArgumentList.Add("--port");
        info.ArgumentList.Add(connection.Port.ToString());
        info.ArgumentList.Add("--username");
        info.ArgumentList.Add(connection.Username!);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.Environment["PGPASSWORD"] = connection.Password ?? "";

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"{tool} failed: {stderr.Result}");
    }

    private static async Task Execute(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    private static DbContextOptions<VeritasAtlasDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options;
}
