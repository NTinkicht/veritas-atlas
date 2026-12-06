using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using VeritasAtlas.Infrastructure.Persistence;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-03 (#472): the migration chain itself against a real PostgreSQL. A fresh database must
/// apply exactly the migrations compiled into the assembly, in order; replaying migrate must be a
/// no-op; the model snapshot must not drift from the migrations; every mapped table must exist after
/// a fresh migrate. Runs when <c>VERITAS_TEST_POSTGRES</c> is set (own <c>*_migchain</c> database) and
/// is inconclusive otherwise.
/// </summary>
[TestClass]
public sealed class MigrationChainTests
{
    [TestMethod]
    public async Task FreshMigrateAppliesEveryAssemblyMigrationInOrderAndLeavesNonePending()
    {
        if (Database() is not { } connectionString) return;
        await using var db = await FreshAsync(connectionString);

        var expected = db.Database.GetMigrations().ToList();
        Assert.IsTrue(expected.Count >= 20, $"expected a real migration chain, found {expected.Count}");
        CollectionAssert.AreEqual(expected, (await db.Database.GetAppliedMigrationsAsync()).ToList());
        Assert.AreEqual(0, (await db.Database.GetPendingMigrationsAsync()).Count());
        CollectionAssert.AreEqual(expected.OrderBy(x => x, StringComparer.Ordinal).ToList(), expected,
            "migration ids must be in chronological (ordinal) order");
    }

    [TestMethod]
    public async Task ReplayingMigrateIsANoOpAndKeepsTheHistoryUnchanged()
    {
        if (Database() is not { } connectionString) return;
        await using var db = await FreshAsync(connectionString);
        var before = await HistoryAsync(connectionString);

        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        CollectionAssert.AreEqual(before, await HistoryAsync(connectionString));
        Assert.AreEqual(db.Database.GetMigrations().Count(), before.Count);
    }

    [TestMethod]
    public async Task ModelSnapshotHasNoDriftFromTheMigrations()
    {
        if (Database() is not { } connectionString) return;
        await using var db = await FreshAsync(connectionString);
        Assert.IsFalse(db.Database.HasPendingModelChanges(),
            "the model differs from the last migration snapshot: add a forward migration");
    }

    [TestMethod]
    public async Task EveryMappedTableExistsAfterAFreshMigrate()
    {
        if (Database() is not { } connectionString) return;
        await using var db = await FreshAsync(connectionString);

        var mapped = db.Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .Where(t => t is not null)
            .Cast<string>()
            .Distinct()
            .ToList();
        var existing = await ScalarListAsync(connectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'");

        foreach (var table in new[]
                 {
                     "tenant_raw_retrievals", "tenant_fetch_attempts", "tenant_parse_runs",
                     "tenant_retrieval_attestations", "tenant_audit_events", "tenant_investigations",
                     "tenant_retrieval_checkpoints", "tenant_source_fetch_policies"
                 })
            CollectionAssert.Contains(mapped, table, $"{table} is not mapped by the model");
        var missing = mapped.Except(existing).ToList();
        Assert.AreEqual(0, missing.Count, "mapped tables missing after migrate: " + string.Join(", ", missing));
    }

    [TestMethod]
    public async Task ADroppedHistoryRowIsDetectedAsAPendingMigration()
    {
        if (Database() is not { } connectionString) return;
        await using var db = await FreshAsync(connectionString);
        var last = db.Database.GetMigrations().Last();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @id";
            delete.Parameters.AddWithValue("id", last);
            Assert.AreEqual(1, await delete.ExecuteNonQueryAsync());
        }

        CollectionAssert.AreEqual(new[] { last }, (await db.Database.GetPendingMigrationsAsync()).ToArray());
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
        builder.Database += "_migchain";
        return builder.ConnectionString;
    }

    private static async Task<VeritasAtlasDbContext> FreshAsync(string connectionString)
    {
        var db = new VeritasAtlasDbContext(
            new DbContextOptionsBuilder<VeritasAtlasDbContext>().UseNpgsql(connectionString).Options);
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        return db;
    }

    private static Task<List<string>> HistoryAsync(string connectionString) =>
        ScalarListAsync(connectionString,
            "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");

    private static async Task<List<string>> ScalarListAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }
}
