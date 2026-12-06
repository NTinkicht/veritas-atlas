using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// PRODUCT.md section 6 decision 2 (#465): every <c>docs/verification/*.md</c> record must carry
/// exactly one verdict line and may only cite repository paths that exist, so a renamed or deleted
/// test or document cannot silently leave a stale "verified" claim behind. Pure file checks, no
/// network or database.
/// </summary>
[TestClass]
public sealed class VerificationRecordTests
{
    private static readonly Regex Verdict = new(
        @"^\*\*Verdict:\*\* (VERIFIED|NOT_VERIFIED)\b", RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex CitedPath = new(
        @"`((?:docs|tests|apps)/[A-Za-z0-9_./\-]+\.(?:md|cs|json|py|ts|tsx))`", RegexOptions.Compiled);

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeritasAtlas.slnx")))
            directory = directory.Parent;
        Assert.IsNotNull(directory, "repository root (VeritasAtlas.slnx) not found");
        return directory.FullName;
    }

    /// <summary>Returns the problems found in one record (empty when it is sound).</summary>
    internal static IReadOnlyList<string> Check(string text, Func<string, bool> exists)
    {
        var problems = new List<string>();
        var verdicts = Verdict.Matches(text).Count;
        if (verdicts != 1)
            problems.Add($"expected exactly one '**Verdict:** VERIFIED|NOT_VERIFIED' line, found {verdicts}");
        var cited = CitedPath.Matches(text).Select(m => m.Groups[1].Value).Distinct().ToList();
        if (cited.Count == 0)
            problems.Add("record cites no repository path");
        problems.AddRange(cited.Where(p => !exists(p)).Select(p => $"cited path does not exist: {p}"));
        return problems;
    }

    [TestMethod]
    public void EveryVerificationRecordHasOneVerdictAndOnlyCitesExistingPaths()
    {
        var root = RepoRoot();
        var records = Directory.GetFiles(Path.Combine(root, "docs", "verification"), "VER-*.md");
        Assert.IsTrue(records.Length >= 1, "no verification record found");
        foreach (var record in records)
        {
            var problems = Check(File.ReadAllText(record), p => File.Exists(Path.Combine(root, p)));
            Assert.AreEqual(0, problems.Count, $"{Path.GetFileName(record)}: {string.Join("; ", problems)}");
        }
    }

    [TestMethod]
    public void TheCheckRejectsAMissingPathAMissingVerdictAndADuplicateVerdict()
    {
        Func<string, bool> exists = p => p == "docs/real.md";
        Assert.AreEqual(0, Check("**Verdict:** VERIFIED\n`docs/real.md`", exists).Count);

        var missingPath = Check("**Verdict:** VERIFIED\n`docs/real.md` `tests/Gone.cs`", exists);
        CollectionAssert.AreEqual(new[] { "cited path does not exist: tests/Gone.cs" }, missingPath.ToArray());

        Assert.IsTrue(Check("`docs/real.md`", exists).Any(p => p.Contains("found 0")));
        Assert.IsTrue(Check("**Verdict:** VERIFIED\n**Verdict:** NOT_VERIFIED\n`docs/real.md`", exists)
            .Any(p => p.Contains("found 2")));
        Assert.IsTrue(Check("**Verdict:** VERIFIED", exists).Any(p => p.Contains("cites no repository path")));
    }

    [TestMethod]
    public void VerificationRecordNamesMatchTheirRowIds()
    {
        var root = RepoRoot();
        foreach (var record in Directory.GetFiles(Path.Combine(root, "docs", "verification"), "*.md"))
            Assert.IsTrue(Regex.IsMatch(Path.GetFileName(record), @"^VER-P[0-2]-\d{2}\.md$"),
                $"unexpected verification record name {Path.GetFileName(record)}");
    }
}
