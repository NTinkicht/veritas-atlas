using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-13 verification: an exhaustive minimal-pair matrix for the claim relation classifier. Every case
/// pins the exact relation and stable reason code, and every case is checked in both argument orders so the
/// verdict, the supersession direction and the per-side attribution never depend on input order.
/// </summary>
[TestClass]
public sealed class ClaimRelationMinimalPairMatrixTests
{
    private static readonly DateOnly D1 = new(2024, 1, 1), D2 = new(2025, 1, 1);

    private static StructuredClaim C(string id, string? value = "5", bool neg = false, string subject = "Acme Ltd",
        string? key = "ent-1", string pred = "employees", DateOnly? asOf = null) =>
        new("t1", id, "ev1:" + id, "src-" + id, subject, key, pred, neg, value, asOf);

    private sealed record Case(string Name, StructuredClaim A, StructuredClaim B, ClaimRelation Relation, string Reason,
        string? Superseded = null, string? Superseding = null);

    private static IEnumerable<Case> Matrix() =>
    [
        // Minimal pairs: only one field differs from an agreeing pair.
        new("agree", C("a", asOf: D1), C("b", asOf: D1), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("agree, value case/space", C("a", "Five"), C("b", "  five "), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("agree, NFKC full-width value", C("a", "５"), C("b", "5"), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("agree, predicate case/space", C("a", pred: " Employees"), C("b", pred: "employees "), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("agree, both negated", C("a", neg: true), C("b", neg: true), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        // Conflicting dates on a repeated fact: agreement, never supersession or conflict.
        new("same value, different dates", C("a", asOf: D1), C("b", asOf: D2), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("same value, one date missing", C("a", asOf: D1), C("b"), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        // Value conflicts and dates.
        new("value conflict, same date", C("a", "5", asOf: D1), C("b", "9", asOf: D1), ClaimRelation.Conflicting, ClaimRelationReasons.ValueConflictSameAsOf),
        new("value change, later date supersedes", C("old", "5", asOf: D1), C("new", "9", asOf: D2), ClaimRelation.Superseded, ClaimRelationReasons.LaterAsOfSupersedes, "old", "new"),
        new("value conflict, first date missing", C("a", "5"), C("b", "9", asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.AsOfMissing),
        new("value conflict, second date missing", C("a", "5", asOf: D1), C("b", "9"), ClaimRelation.Unresolved, ClaimRelationReasons.AsOfMissing),
        new("value conflict, both dates missing", C("a", "5"), C("b", "9"), ClaimRelation.Unresolved, ClaimRelationReasons.AsOfMissing),
        // Negations.
        new("negation, same date", C("a", asOf: D1), C("b", neg: true, asOf: D1), ClaimRelation.Conflicting, ClaimRelationReasons.PolarityConflict),
        new("negation, later date supersedes", C("old", asOf: D1), C("new", neg: true, asOf: D2), ClaimRelation.Superseded, ClaimRelationReasons.LaterAsOfSupersedes, "old", "new"),
        new("negation, both dates missing", C("a"), C("b", neg: true), ClaimRelation.Unresolved, ClaimRelationReasons.AsOfMissing),
        new("negations of different values", C("a", "5", neg: true, asOf: D1), C("b", "9", neg: true, asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.BothNegatedDifferentValue),
        new("opposite polarity, different values", C("a", "5", neg: true, asOf: D1), C("b", "9", asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.OppositePolarityDifferentValue),
        // Boolean-shaped claims (no value): polarity alone decides, with the same temporal rules.
        new("no value, same polarity", C("a", null, asOf: D1), C("b", null, asOf: D2), ClaimRelation.Agreeing, ClaimRelationReasons.SameValueSamePolarity),
        new("no value, negated same date", C("a", null, asOf: D1), C("b", null, neg: true, asOf: D1), ClaimRelation.Conflicting, ClaimRelationReasons.PolarityConflict),
        new("no value, negated later", C("old", null, asOf: D1), C("new", null, neg: true, asOf: D2), ClaimRelation.Superseded, ClaimRelationReasons.LaterAsOfSupersedes, "old", "new"),
        new("no value, negated undated", C("a", null), C("b", null, neg: true, asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.AsOfMissing),
        // Value-present vs value-absent: different claim shapes stay unresolved whatever the dates or polarity (#495).
        new("value vs no value, same date", C("a", "5", asOf: D1), C("b", null, asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.ValueShapeMismatch),
        new("value vs no value, later date", C("a", "5", asOf: D1), C("b", null, asOf: D2), ClaimRelation.Unresolved, ClaimRelationReasons.ValueShapeMismatch),
        new("value vs no value, undated", C("a", "5"), C("b", null), ClaimRelation.Unresolved, ClaimRelationReasons.ValueShapeMismatch),
        new("value vs no value, negated", C("a", "5", asOf: D1), C("b", null, neg: true, asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.ValueShapeMismatch),
        new("value vs blank value, negated", C("a", "5", neg: true, asOf: D1), C("b", "  ", asOf: D2), ClaimRelation.Unresolved, ClaimRelationReasons.ValueShapeMismatch),
        // Entity collisions and unresolved entities (uncertainty is never promoted to a conflict).
        new("name collision, different values", C("a", "5", asOf: D1), C("b", "9", key: "ent-2", asOf: D1), ClaimRelation.Unrelated, ClaimRelationReasons.EntityKeyMismatch),
        new("name collision, same value", C("a"), C("b", key: "ent-2"), ClaimRelation.Unrelated, ClaimRelationReasons.EntityKeyMismatch),
        new("canonical keys are exact, no case folding", C("a", "5", asOf: D1), C("b", "9", key: "ENT-1", asOf: D1), ClaimRelation.Unrelated, ClaimRelationReasons.EntityKeyMismatch),
        new("entity key missing", C("a", "5", key: null, asOf: D1), C("b", "9", asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.EntityUnresolved),
        new("entity key empty", C("a", "5", asOf: D1), C("b", "9", key: "", asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.EntityUnresolved),
        new("entity key whitespace", C("a", "5", key: " \t ", asOf: D1), C("b", "9", asOf: D1), ClaimRelation.Unresolved, ClaimRelationReasons.EntityUnresolved),
        // False positives: differing subject or predicate never relate, even with conflicting values on one date.
        new("different subject", C("a", "5", asOf: D1), C("b", "9", subject: "Acme Holdings", asOf: D1), ClaimRelation.Unrelated, ClaimRelationReasons.DifferentSubject),
        new("different predicate", C("a", "5", asOf: D1), C("b", "9", pred: "revenue", asOf: D1), ClaimRelation.Unrelated, ClaimRelationReasons.DifferentPredicate),
        new("different subject beats unresolved entity", C("a", key: null), C("b", subject: "Other Co"), ClaimRelation.Unrelated, ClaimRelationReasons.DifferentSubject),
    ];

    [TestMethod]
    public void EveryMinimalPairHasItsExactRelationAndReason_InBothArgumentOrders()
    {
        foreach (var c in Matrix())
        {
            foreach (var (x, y) in new[] { (c.A, c.B), (c.B, c.A) })
            {
                var r = ClaimRelationClassifier.Classify(x, y);
                Assert.AreEqual(c.Relation, r.Relation, c.Name);
                Assert.AreEqual(c.Reason, r.Reason, c.Name);
                Assert.AreEqual(c.Superseded, r.SupersededClaimId, c.Name);
                Assert.AreEqual(c.Superseding, r.SupersedingClaimId, c.Name);
            }
        }
    }

    [TestMethod]
    public void AttributionFollowsEachArgumentAndSwapsWithArgumentOrder()
    {
        foreach (var c in Matrix())
        {
            var ab = ClaimRelationClassifier.Classify(c.A, c.B);
            var ba = ClaimRelationClassifier.Classify(c.B, c.A);
            Assert.AreEqual((c.A.ClaimId, c.A.EvidenceRef, c.A.SourceId), (ab.FirstClaimId, ab.FirstEvidenceRef, ab.FirstSourceId), c.Name);
            Assert.AreEqual((c.B.ClaimId, c.B.EvidenceRef, c.B.SourceId), (ab.SecondClaimId, ab.SecondEvidenceRef, ab.SecondSourceId), c.Name);
            Assert.AreEqual((ab.FirstClaimId, ab.FirstEvidenceRef, ab.FirstSourceId), (ba.SecondClaimId, ba.SecondEvidenceRef, ba.SecondSourceId), c.Name);
            Assert.AreEqual((ab.SecondClaimId, ab.SecondEvidenceRef, ab.SecondSourceId), (ba.FirstClaimId, ba.FirstEvidenceRef, ba.FirstSourceId), c.Name);
        }
    }

    [TestMethod]
    public void ClassificationIsDeterministicAcrossRepeatedCalls()
    {
        foreach (var c in Matrix())
        {
            var first = ClaimRelationClassifier.Classify(c.A, c.B);
            for (var i = 0; i < 3; i++) Assert.AreEqual(first, ClaimRelationClassifier.Classify(c.A, c.B), c.Name);
        }
    }

    [TestMethod]
    public void SupersessionNeedsStrictlyLaterDateAndOnlyEverNamesThePairsOwnClaims()
    {
        foreach (var c in Matrix())
        {
            var r = ClaimRelationClassifier.Classify(c.A, c.B);
            if (r.Relation != ClaimRelation.Superseded)
            {
                Assert.IsNull(r.SupersededClaimId, c.Name);
                Assert.IsNull(r.SupersedingClaimId, c.Name);
                continue;
            }
            var older = r.SupersededClaimId == c.A.ClaimId ? c.A : c.B;
            var newer = r.SupersedingClaimId == c.A.ClaimId ? c.A : c.B;
            Assert.AreNotEqual(older.ClaimId, newer.ClaimId, c.Name);
            Assert.IsTrue(older.AsOf < newer.AsOf, c.Name);
        }
    }

    [TestMethod]
    public void NullArgumentsAreRefused()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => ClaimRelationClassifier.Classify(null!, C("b")));
        Assert.ThrowsExactly<ArgumentNullException>(() => ClaimRelationClassifier.Classify(C("a"), null!));
    }
}
