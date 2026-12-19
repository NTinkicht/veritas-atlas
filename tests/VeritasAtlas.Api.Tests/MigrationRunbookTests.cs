using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-18 gap 5 (#563): the backup/restore runbook must carry the procedure for applying forward
/// migrations that alter existing tables (bounded <c>lock_timeout</c>, bounded retry, backup
/// precondition, restore rollback), and every test it cites as proof must still exist. Pure file checks.
/// </summary>
[TestClass]
public sealed class MigrationRunbookTests
{
    private static readonly string[] RequiredPhrases =
    {
        "## Applying forward migrations",
        "lock_timeout",
        "55P03",
        "at most 5 attempts",
        "do not raise `lock_timeout`",
        "verified backup",
        "Rollback below",
    };

    private static readonly (string Test, string File)[] CitedTests =
    {
        ("GrowthWindowAppliesUnderALiveReaderWithoutRewritingExistingTables", "GrowthMigrationLockTests.cs"),
        ("ControlAnAlterOfAnExistingTableIsBlockedByTheSameReaderAndAppliesAfterIt", "GrowthMigrationLockTests.cs"),
        ("ForwardMigrationRollbackDrillTests", "ForwardMigrationRollbackDrillTests.cs"),
    };

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeritasAtlas.slnx")))
            directory = directory.Parent;
        Assert.IsNotNull(directory, "repository root (VeritasAtlas.slnx) not found");
        return directory.FullName;
    }

    /// <summary>Returns what the runbook text is missing (empty when it is sound).</summary>
    internal static IReadOnlyList<string> Missing(string runbook) =>
        RequiredPhrases.Where(p => !runbook.Contains(p, StringComparison.Ordinal)).ToList();

    [TestMethod]
    public void TheRunbookDocumentsTheBoundedLockTimeoutProcedure()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "operations", "BACKUP_RESTORE_RUNBOOK.md"));
        var missing = Missing(text);
        Assert.AreEqual(0, missing.Count, "runbook lacks: " + string.Join("; ", missing));
    }

    [TestMethod]
    public void TheCheckRejectsARunbookWithoutTheSectionOrWithAnUnboundedRetry()
    {
        Assert.IsTrue(Missing("# Backup and restore runbook\n## Rollback\n").Count == RequiredPhrases.Length);
        var real = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "operations", "BACKUP_RESTORE_RUNBOOK.md"));
        Assert.AreEqual(0, Missing(real).Count, "positive control");
        Assert.IsTrue(Missing(real.Replace("at most 5 attempts", "until it succeeds")).Contains("at most 5 attempts"));
        Assert.IsTrue(Missing(real.Replace("55P03", "")).Contains("55P03"));
    }

    [TestMethod]
    public void EveryTestTheRunbookCitesStillExists()
    {
        var root = RepoRoot();
        var runbook = File.ReadAllText(Path.Combine(root, "docs", "operations", "BACKUP_RESTORE_RUNBOOK.md"));
        foreach (var (test, file) in CitedTests)
        {
            StringAssert.Contains(runbook, test, $"runbook no longer cites {test}");
            var source = File.ReadAllText(Path.Combine(root, "tests", "VeritasAtlas.Api.Tests", file));
            StringAssert.Contains(source, test, $"{file} no longer defines {test}");
        }
    }
}
