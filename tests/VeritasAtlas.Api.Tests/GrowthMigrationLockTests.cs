using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-18 gap 5 (#561): the publication/workspace growth migrations can be applied to a live database
/// without blocking readers of existing tables and without rewriting them. A concurrent reader transaction
/// holds ACCESS SHARE on every existing table while each growth window is applied with a short
/// <c>lock_timeout</c>; every existing table must keep its <c>relfilenode</c>. The sensitivity control applies
/// <c>RawRetrievalPurge</c> (an <c>ALTER TABLE</c> on an existing table) under the same reader and must fail
/// with <c>55P03</c>, proving the harness detects a blocking migration. Runs when <c>VERITAS_TEST_POSTGRES</c>
/// is set (own <c>*_growthlock</c> database) and is inconclusive otherwise.
/// </summary>
[TestClass]
public sealed class GrowthMigrationLockTests
{
    private const string LockTimeout = "2s";

    [TestMethod]
    [DataRow("20261111090000_TenantSavedSearches", "20261113090000_InvestigationFolders", DisplayName = "workspace growth")]
    [DataRow("20261114090000_SavedSearchVersions", "20261118090000_PublicationRevisionEvidence", DisplayName = "publication growth")]
    public async Task GrowthWindowAppliesUnderALiveReaderWithoutRewritingExistingTables(string baseMigration, string target)
    {
        if (Database() is not { } connectionString) return;
        await MigrateFreshToAsync(connectionString, baseMigration);
        var before = await RelfilenodesAsync(connectionString);
        Assert.IsTrue(before.Count >= 20, $"expected the existing schema, found {before.Count} tables");

        await using (var reader = await HoldReaderLockOnAsync(connectionString, before.Keys))
        {
            await MigrateToAsync(WithLockTimeout(connectionString), target);
            await reader.RollbackAsync();
        }

        var after = await RelfilenodesAsync(connectionString);
        foreach (var (table, node) in before)
        {
            Assert.IsTrue(after.TryGetValue(table, out var now), $"{table} disappeared");
            Assert.AreEqual(node, now, $"{table} was rewritten by the growth window");
        }

        Assert.IsTrue(after.Count > before.Count, "the growth window must add tables");
        await using var db = Context(connectionString);
        Assert.AreEqual(target, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }

    [TestMethod]
    public async Task ControlAnAlterOfAnExistingTableIsBlockedByTheSameReaderAndAppliesAfterIt()
    {
        if (Database() is not { } connectionString) return;
        const string purge = "20261119090000_RawRetrievalPurge";
        await MigrateFreshToAsync(connectionString, "20261118090000_PublicationRevisionEvidence");
        var tables = (await RelfilenodesAsync(connectionString)).Keys;

        await using (var reader = await HoldReaderLockOnAsync(connectionString, tables))
        {
            // The Npgsql execution strategy wraps the lock-timeout cancellation; the cause must be 55P03.
            var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => MigrateToAsync(WithLockTimeout(connectionString), purge));
            var cause = Assert.IsInstanceOfType<PostgresException>(failure.InnerException);
            Assert.AreEqual(PostgresErrorCodes.LockNotAvailable, cause.SqlState);
            await reader.RollbackAsync();
        }

        await using (var db = Context(connectionString))
        {
            CollectionAssert.Contains((await db.Database.GetPendingMigrationsAsync()).ToList(), purge,
                "a migration refused by lock_timeout must stay pending");
        }

        await MigrateToAsync(WithLockTimeout(connectionString), purge);
        await using var done = Context(connectionString);
        Assert.AreEqual(purge, (await done.Database.GetAppliedMigrationsAsync()).Last());
    }

    // ACCESS SHARE is what every plain SELECT takes. The EF history table is excluded: EF itself locks it
    // exclusively to serialise migrators, and readers of the application never touch it.
    private static async Task<ReaderLock> HoldReaderLockOnAsync(string connectionString, IEnumerable<string> tables)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        var names = tables.Where(t => t != "__EFMigrationsHistory").Select(t => $"\"{t}\"").ToList();
        Assert.IsTrue(names.Count >= 20, $"expected to lock the existing schema, found {names.Count} tables");
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"LOCK TABLE {string.Join(", ", names)} IN ACCESS SHARE MODE";
        await command.ExecuteNonQueryAsync();
        return new ReaderLock(connection, transaction);
    }

    private sealed class ReaderLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public Task RollbackAsync() => transaction.RollbackAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static async Task MigrateFreshToAsync(string connectionString, string migration)
    {
        await using var db = Context(connectionString);
        await db.Database.EnsureDeletedAsync();
        await db.GetService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task MigrateToAsync(string connectionString, string migration)
    {
        await using var db = Context(connectionString);
        await db.GetService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task<Dictionary<string, long>> RelfilenodesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT c.relname, c.relfilenode::bigint FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE n.nspname = 'public' AND c.relkind = 'r'";
        var nodes = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) nodes[reader.GetString(0)] = reader.GetInt64(1);
        return nodes;
    }

    private static string WithLockTimeout(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Options = $"-c lock_timeout={LockTimeout}" }.ConnectionString;

    private static VeritasAtlasDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options);

    private static string? Database()
    {
        var connectionString = Environment.GetEnvironmentVariable("VERITAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Inconclusive("VERITAS_TEST_POSTGRES is not set.");
            return null;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += "_growthlock";
        return builder.ConnectionString;
    }
}
