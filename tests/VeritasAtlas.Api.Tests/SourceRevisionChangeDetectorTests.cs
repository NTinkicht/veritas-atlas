using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Tests;

/// <summary>VER-P1-03 (#426): deterministic revision detection over digests. Fixtures are SYNTHETIC.</summary>
[TestClass]
public sealed class SourceRevisionChangeDetectorTests
{
    private static readonly Guid Source = Guid.Parse("c3333333-3333-4333-8333-333333333333");
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static TenantRawRetrievalModel Row(int n, string digest, string uri = "https://example.test/a") =>
        new(Guid.Parse($"00000000-0000-4000-8000-{n:D12}"), Source, "key-" + n, uri, digest, 10,
            T0.AddDays(n), T0.AddDays(n));

    [TestMethod]
    public void NoRowsIsNone()
    {
        var r = SourceRevisionChangeDetector.Detect([]);
        Assert.AreEqual(SourceRevisionStatus.None, r.Status);
        Assert.IsNull(r.LatestRetrievalId);
        Assert.AreEqual(0, r.DigestTransitions);
    }

    [TestMethod]
    public void OneRowIsBaselineAndRaisesNoChange()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Baseline, r.Status);
        Assert.AreEqual("aa", r.LatestSha256);
        Assert.IsNull(r.PreviousRetrievalId);
    }

    [TestMethod]
    public void IdenticalDigestsAreUnchangedEvenWhenUriAndTimeDiffer()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(3, "aa", "https://example.test/b"), Row(2, "aa"), Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Unchanged, r.Status);
        Assert.AreEqual(0, r.DigestTransitions);
    }

    [TestMethod]
    public void DifferentNewestDigestIsChangedWithPreviousIdentified()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(2, "bb"), Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Changed, r.Status);
        Assert.AreEqual(Row(2, "bb").Id, r.LatestRetrievalId);
        Assert.AreEqual(Row(1, "aa").Id, r.PreviousRetrievalId);
        Assert.AreEqual("aa", r.PreviousSha256);
        Assert.AreEqual(1, r.DigestTransitions);
    }

    [TestMethod]
    public void RevertToAnOlderDigestIsStillChangedAndCountsBothTransitions()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(3, "aa"), Row(2, "bb"), Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Changed, r.Status);
        Assert.AreEqual(2, r.DigestTransitions);
    }

    [TestMethod]
    public void OldChangeBehindAnUnchangedPairDoesNotRaiseChange()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(3, "bb"), Row(2, "bb"), Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Unchanged, r.Status);
        Assert.AreEqual(1, r.DigestTransitions);
    }

    [TestMethod]
    public void DigestComparisonIsCaseSensitiveOrdinal()
    {
        var r = SourceRevisionChangeDetector.Detect([Row(2, "AA"), Row(1, "aa")]);
        Assert.AreEqual(SourceRevisionStatus.Changed, r.Status);
    }
}
