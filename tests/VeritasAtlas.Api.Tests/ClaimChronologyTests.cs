using VeritasAtlas.Domain.Provenance;

namespace VeritasAtlas.Api.Tests;

/// <summary>VER-P1-04 slice 1: chronology and entity linking over SYNTHETIC claims.</summary>
[TestClass]
public sealed class ClaimChronologyTests
{
    private static readonly DateOnly D1 = new(2024, 1, 1), D2 = new(2025, 1, 1), D3 = new(2026, 1, 1);

    private static StructuredClaim C(string id, DateOnly? asOf, string value = "5", bool neg = false,
        string subject = "Acme Ltd", string? key = "ent-1", string pred = "employees", string tenant = "t1") =>
        new(tenant, id, "ev1:" + id, "src-" + id, subject, key, pred, neg, value, asOf);

    private static ChronologyEntry E(ClaimChronology c, string id) =>
        c.Entities.SelectMany(e => e.Entries.Concat(e.Undated))
            .Concat(c.Unlinked is null ? [] : c.Unlinked.Entries.Concat(c.Unlinked.Undated))
            .Single(x => x.ClaimId == id);

    [TestMethod]
    public void OrdersByDateThenClaimId_AndIsIndependentOfInputOrder()
    {
        var forward = ClaimChronologyBuilder.Build([C("c", D3, "7"), C("a", D1, "3"), C("b", D2, "5")]);
        var shuffled = ClaimChronologyBuilder.Build([C("b", D2, "5"), C("c", D3, "7"), C("a", D1, "3")]);
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, forward.Entities.Single().Entries.Select(e => e.ClaimId).ToArray());
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(forward), System.Text.Json.JsonSerializer.Serialize(shuffled));
    }

    [TestMethod]
    public void UndatedClaims_AreNeverPlacedOnTheTimeline()
    {
        var chronology = ClaimChronologyBuilder.Build([C("a", D1), C("u", null, "9")]);
        var entity = chronology.Entities.Single();
        CollectionAssert.AreEqual(new[] { "a" }, entity.Entries.Select(e => e.ClaimId).ToArray());
        CollectionAssert.AreEqual(new[] { "u" }, entity.Undated.Select(e => e.ClaimId).ToArray());
        CollectionAssert.Contains(E(chronology, "u").Flags.ToList(), ClaimChronologyBuilder.Undated);
    }

    [TestMethod]
    public void SimilarNamesWithDifferentEntityKeys_AreFlaggedButNeverMerged()
    {
        var chronology = ClaimChronologyBuilder.Build([
            C("a", D1, subject: "Acme Ltd", key: "ent-1"), C("b", D1, subject: "ACME, Ltd.", key: "ent-2")]);
        Assert.AreEqual(2, chronology.Entities.Count);
        foreach (var id in new[] { "a", "b" })
            CollectionAssert.Contains(E(chronology, id).Flags.ToList(), ClaimChronologyBuilder.SimilarName);
    }

    [TestMethod]
    public void UnresolvedEntity_IsNeverLinkedByName_AndSkipsDuplicateDetection()
    {
        var chronology = ClaimChronologyBuilder.Build([
            C("a", D1, key: "ent-1"), C("b", D1, key: null), C("c", D1, key: null)]);
        Assert.AreEqual(1, chronology.Entities.Single().Entries.Count);
        Assert.IsNull(chronology.Unlinked!.EntityKey);
        var flags = E(chronology, "b").Flags;
        CollectionAssert.Contains(flags.ToList(), ClaimChronologyBuilder.EntityUnresolved);
        CollectionAssert.Contains(flags.ToList(), ClaimChronologyBuilder.SimilarName);
        CollectionAssert.DoesNotContain(flags.ToList(), ClaimChronologyBuilder.SameEventDuplicate);
        Assert.IsNull(E(chronology, "c").DuplicateOfClaimId);
    }

    [TestMethod]
    public void SameEventDuplicates_AreAllKeptAndPointAtTheFirstClaim()
    {
        var chronology = ClaimChronologyBuilder.Build([C("b", D1, " 5 "), C("a", D1, "5"), C("c", D1, "5")]);
        Assert.AreEqual(3, chronology.Entities.Single().Entries.Count);
        Assert.IsNull(E(chronology, "a").DuplicateOfClaimId);
        Assert.AreEqual("a", E(chronology, "b").DuplicateOfClaimId);
        Assert.AreEqual("a", E(chronology, "c").DuplicateOfClaimId);
        CollectionAssert.Contains(E(chronology, "a").Flags.ToList(), ClaimChronologyBuilder.SameEventDuplicate);
    }

    [TestMethod]
    public void SameDateDisagreement_IsFlaggedNotCollapsed_AndOppositePolarityCounts()
    {
        var byValue = ClaimChronologyBuilder.Build([C("a", D1, "5"), C("b", D1, "9")]);
        var byPolarity = ClaimChronologyBuilder.Build([C("a", D1, "5"), C("b", D1, "5", neg: true)]);
        foreach (var chronology in new[] { byValue, byPolarity })
            foreach (var id in new[] { "a", "b" })
            {
                CollectionAssert.Contains(E(chronology, id).Flags.ToList(), ClaimChronologyBuilder.SameDateDisagreement);
                Assert.IsNull(E(chronology, id).DuplicateOfClaimId);
            }
    }

    [TestMethod]
    public void DuplicatesAreDetectedInsideADisagreeingSlot()
    {
        var chronology = ClaimChronologyBuilder.Build([C("a", D1, "5"), C("b", D1, "5"), C("c", D1, "9")]);
        foreach (var id in new[] { "a", "b", "c" })
            CollectionAssert.Contains(E(chronology, id).Flags.ToList(), ClaimChronologyBuilder.SameDateDisagreement);
        CollectionAssert.Contains(E(chronology, "a").Flags.ToList(), ClaimChronologyBuilder.SameEventDuplicate);
        CollectionAssert.Contains(E(chronology, "b").Flags.ToList(), ClaimChronologyBuilder.SameEventDuplicate);
        Assert.AreEqual("a", E(chronology, "b").DuplicateOfClaimId);
        CollectionAssert.DoesNotContain(E(chronology, "c").Flags.ToList(), ClaimChronologyBuilder.SameEventDuplicate);
        Assert.IsNull(E(chronology, "c").DuplicateOfClaimId);
    }

    [TestMethod]
    public void EveryEntryKeepsItsOwnSubject_EvenInTheUnresolvedBucket()
    {
        var chronology = ClaimChronologyBuilder.Build([
            C("a", D1, "5", subject: "Acme", key: null), C("b", D1, "9", subject: "Beta", key: null)]);
        Assert.AreEqual("Acme", E(chronology, "a").Subject);
        Assert.AreEqual("Beta", E(chronology, "b").Subject);
        var swapped = ClaimChronologyBuilder.Build([
            C("a", D1, "5", subject: "Beta", key: null), C("b", D1, "9", subject: "Acme", key: null)]);
        Assert.AreNotEqual(System.Text.Json.JsonSerializer.Serialize(chronology), System.Text.Json.JsonSerializer.Serialize(swapped));
    }

    [TestMethod]
    public void DifferentPredicateOrDate_IsNeitherDuplicateNorDisagreement()
    {
        var chronology = ClaimChronologyBuilder.Build([C("a", D1), C("b", D2, "9"), C("c", D1, "9", pred: "revenue")]);
        foreach (var id in new[] { "a", "b", "c" }) Assert.AreEqual(0, E(chronology, id).Flags.Count);
    }

    [TestMethod]
    public void FailsClosedOnEmptyOversizeMixedTenantAndDuplicateIds()
    {
        Assert.ThrowsExactly<ArgumentException>(() => ClaimChronologyBuilder.Build([]));
        Assert.ThrowsExactly<ArgumentException>(() => ClaimChronologyBuilder.Build(
            Enumerable.Range(0, 201).Select(i => C("c" + i, D1)).ToList()));
        Assert.ThrowsExactly<ArgumentException>(() => ClaimChronologyBuilder.Build([C("a", D1), C("b", D1, tenant: "t2")]));
        Assert.ThrowsExactly<ArgumentException>(() => ClaimChronologyBuilder.Build([C("a", D1), C("a", D2)]));
        Assert.ThrowsExactly<ArgumentException>(() => ClaimChronologyBuilder.Build([C(" ", D1)]));
    }
}
