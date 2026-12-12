using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Tests;

/// <summary>VER-P0-14 verification: golden fixtures, sensitivity, missing-versus-zero and degradation proofs for the confidence labeler.</summary>
[TestClass]
public sealed class ConfidenceLabelerGoldenMatrixTests
{
    private static ConfidenceInputs I(int? sup = 2, int? src = 2, int? con = 0, int? sps = 0, int? stale = 0, int? unk = 0, int? unres = 0) =>
        new(sup, src, con, sps, stale, unk, unres);

    private const string M = ConfidenceReasons.MultipleIndependentSources;
    private const string S = ConfidenceReasons.SingleIndependentSource;

    public static IEnumerable<object[]> Golden() =>
    [
        // name, inputs, band, reasons (exact and ordered)
        ["clean multi-source", I(), ConfidenceBand.High, new[] { M }],
        ["clean single source", I(src: 1), ConfidenceBand.Medium, new[] { S }],
        ["one supporting item, two sources", I(sup: 1), ConfidenceBand.High, new[] { M }],
        ["stale multi", I(stale: 1), ConfidenceBand.Medium, new[] { M, ConfidenceReasons.StaleEvidence }],
        ["stale single floors at low", I(src: 1, stale: 1), ConfidenceBand.Low, new[] { S, ConfidenceReasons.StaleEvidence }],
        ["unknown freshness single", I(src: 1, unk: 1), ConfidenceBand.Low, new[] { S, ConfidenceReasons.UnknownFreshness }],
        ["unresolved multi", I(unres: 1), ConfidenceBand.Medium, new[] { M, ConfidenceReasons.UnresolvedRelations }],
        ["conflict multi", I(con: 1), ConfidenceBand.Low, new[] { M, ConfidenceReasons.ConflictingEvidence }],
        ["superseded single", I(src: 1, sps: 1), ConfidenceBand.Low, new[] { S, ConfidenceReasons.SupersededEvidence }],
        ["conflict plus stale never below low", I(con: 1, stale: 1), ConfidenceBand.Low, new[] { M, ConfidenceReasons.ConflictingEvidence, ConfidenceReasons.StaleEvidence }],
        ["everything wrong but supported", I(src: 1, con: 3, sps: 2, stale: 4, unk: 5, unres: 6), ConfidenceBand.Low,
            new[] { S, ConfidenceReasons.ConflictingEvidence, ConfidenceReasons.SupersededEvidence, ConfidenceReasons.StaleEvidence, ConfidenceReasons.UnknownFreshness, ConfidenceReasons.UnresolvedRelations }],
        ["no supporting evidence", I(sup: 0), ConfidenceBand.Insufficient, new[] { ConfidenceReasons.NoSupport }],
        ["no independent source", I(src: 0), ConfidenceBand.Insufficient, new[] { ConfidenceReasons.NoSupport }],
        ["no support beats conflict", I(sup: 0, con: 5), ConfidenceBand.Insufficient, new[] { ConfidenceReasons.NoSupport }],
        ["missing beats no support", I(sup: 0, unk: null), ConfidenceBand.Insufficient, new[] { ConfidenceReasons.InputMissing }],
    ];

    [TestMethod]
    [DynamicData(nameof(Golden))]
    public void GoldenFixture_BandAndReasonsAreExactAndReproducible(string name, ConfidenceInputs input, ConfidenceBand band, string[] reasons)
    {
        for (var n = 0; n < 3; n++)
        {
            var label = ConfidenceLabeler.Label(input);
            Assert.AreEqual(band, label.Band, name);
            CollectionAssert.AreEqual(reasons, label.Reasons.ToList(), name);
        }
    }

    [TestMethod]
    public void Magnitude_DoesNotChangeTheBand_NoFalsePrecision()
    {
        // Counts beyond the one/two-source and zero/non-zero thresholds carry no extra weight.
        foreach (var big in new[] { 2, 3, 100, 100_000, int.MaxValue })
        {
            Assert.AreEqual(ConfidenceBand.High, ConfidenceLabeler.Label(I(sup: big, src: big)).Band);
            Assert.AreEqual(ConfidenceBand.Low, ConfidenceLabeler.Label(I(con: big)).Band);
            Assert.AreEqual(ConfidenceBand.Medium, ConfidenceLabeler.Label(I(stale: big)).Band);
            CollectionAssert.AreEqual(
                ConfidenceLabeler.Label(I(stale: 1, unk: 1)).Reasons.ToList(),
                ConfidenceLabeler.Label(I(stale: big, unk: big)).Reasons.ToList());
        }
        Assert.AreEqual(ConfidenceLabeler.Label(I(sup: 1)).Band, ConfidenceLabeler.Label(I(sup: 1_000)).Band);
    }

    [TestMethod]
    public void MissingIsNeverTreatedAsZero_ForEverySignal()
    {
        var clean = new int?[] { 2, 2, 0, 0, 0, 0, 0 };
        for (var slot = 0; slot < clean.Length; slot++)
        {
            var withZero = (int?[])clean.Clone();
            if (slot >= 2) withZero[slot] = 0;
            var withNull = (int?[])clean.Clone();
            withNull[slot] = null;
            var zeroLabel = ConfidenceLabeler.Label(From(withZero));
            var nullLabel = ConfidenceLabeler.Label(From(withNull));
            Assert.AreEqual(ConfidenceBand.Insufficient, nullLabel.Band, "slot " + slot);
            CollectionAssert.AreEqual(new[] { ConfidenceReasons.InputMissing }, nullLabel.Reasons.ToList(), "slot " + slot);
            if (slot >= 2)
            {
                Assert.AreEqual(ConfidenceBand.High, zeroLabel.Band, "slot " + slot);
                Assert.AreNotEqual(zeroLabel.Band, nullLabel.Band, "slot " + slot);
            }
        }

        static ConfidenceInputs From(int?[] v) => new(v[0], v[1], v[2], v[3], v[4], v[5], v[6]);
    }

    [TestMethod]
    public void EachNegativeSignal_StrictlyDegradesAnOtherwiseIdenticalCleanRecord()
    {
        var clean = ConfidenceLabeler.Label(I()).Band;
        Assert.AreEqual(ConfidenceBand.High, clean);
        foreach (var degraded in new[] { I(con: 1), I(sps: 1), I(stale: 1), I(unk: 1), I(unres: 1) })
        {
            var label = ConfidenceLabeler.Label(degraded);
            Assert.IsTrue(label.Band < clean);
            Assert.IsTrue(label.Reasons.Count == 2, "a degraded record always names its degradation reason");
        }
    }

    [TestMethod]
    public void ExhaustiveGrid_IsMonotoneAndNeverEmitsInsufficientWhenSupportedAndComplete()
    {
        var levels = new[] { 0, 1, 2 };
        foreach (var src in new[] { 1, 2 })
        foreach (var con in levels) foreach (var sps in levels) foreach (var st in levels)
        foreach (var unk in levels) foreach (var unr in levels)
        {
            var label = ConfidenceLabeler.Label(I(src: src, con: con, sps: sps, stale: st, unk: unk, unres: unr));
            Assert.AreNotEqual(ConfidenceBand.Insufficient, label.Band);
            Assert.IsTrue(label.Reasons.Count >= 1);
            var ceiling = src == 1 ? ConfidenceBand.Medium : ConfidenceBand.High;
            Assert.IsTrue(label.Band <= ceiling);
            var negatives = (con > 0 ? 1 : 0) + (sps > 0 ? 1 : 0) + (st > 0 ? 1 : 0) + (unk > 0 ? 1 : 0) + (unr > 0 ? 1 : 0);
            Assert.AreEqual(negatives == 0, label.Band == ceiling, "only a record with no negative signal reaches its ceiling");
            if (con > 0 || sps > 0) Assert.AreEqual(ConfidenceBand.Low, label.Band);
        }
    }

    [TestMethod]
    public void PublicConfidence_AcceptsOnlyExactBandNames_NoNumericScore()
    {
        foreach (var name in Enum.GetNames<ConfidenceBand>())
            Assert.IsTrue(PublicVisibilityRules.IsPublicConfidence(name), name);
        foreach (var bad in new string?[] { null, "", " ", "high", "HIGH", "0.75", "75%", "3", "High ", "Very high", "certain" })
            Assert.IsFalse(PublicVisibilityRules.IsPublicConfidence(bad), bad ?? "null");
    }
}
