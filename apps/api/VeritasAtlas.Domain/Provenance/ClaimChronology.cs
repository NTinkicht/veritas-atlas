namespace VeritasAtlas.Domain.Provenance;

/// <summary>One claim placed on (or kept off) an entity timeline, with its honest uncertainty flags.</summary>
public sealed record ChronologyEntry(
    string ClaimId, string EvidenceRef, string? SourceId, string Predicate, bool Negated, string? Value,
    DateOnly? AsOf, IReadOnlyList<string> Flags, string? DuplicateOfClaimId, string Subject);

/// <summary>Claims sharing one resolved entity key (or, with a null key, all claims whose entity is unresolved).</summary>
public sealed record EntityChronology(
    string? EntityKey, IReadOnlyList<string> Subjects,
    IReadOnlyList<ChronologyEntry> Entries, IReadOnlyList<ChronologyEntry> Undated);

public sealed record ClaimChronology(
    string TenantId, IReadOnlyList<EntityChronology> Entities, EntityChronology? Unlinked);

/// <summary>
/// Pure deterministic chronology and entity linking over structured claims (VER-P1-04 slice 1). Claims are
/// linked ONLY by a resolved entity key, never by a similar name: a subject that looks like another entity
/// is flagged <c>similar_name_other_entity</c> but not merged. Undated claims are never placed on the
/// timeline. Same-date claims that agree are flagged <c>same_event_duplicate</c> (all kept, none dropped);
/// same-date claims that differ are flagged <c>same_date_disagreement</c> because their order is ambiguous.
/// Output does not depend on input order. Fail-closed on empty, oversize, mixed-tenant or duplicate input.
/// </summary>
public static class ClaimChronologyBuilder
{
    public const int MaxClaims = 200;
    public const string Undated = "undated";
    public const string EntityUnresolved = "entity_unresolved";
    public const string SimilarName = "similar_name_other_entity";
    public const string SameEventDuplicate = "same_event_duplicate";
    public const string SameDateDisagreement = "same_date_disagreement";

    public static ClaimChronology Build(IReadOnlyList<StructuredClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        if (claims.Count == 0) throw new ArgumentException("At least one claim is required.", nameof(claims));
        if (claims.Count > MaxClaims) throw new ArgumentException($"At most {MaxClaims} claims per chronology.", nameof(claims));
        if (claims.Any(c => c is null)) throw new ArgumentException("Claims must not contain null.", nameof(claims));
        var tenant = claims[0].TenantId;
        if (string.IsNullOrWhiteSpace(tenant) || claims.Any(c => !string.Equals(c.TenantId, tenant, StringComparison.Ordinal)))
            throw new ArgumentException("All claims must belong to the same non-empty tenant.", nameof(claims));
        if (claims.Any(c => string.IsNullOrWhiteSpace(c.ClaimId)))
            throw new ArgumentException("Claim ids must be non-empty.", nameof(claims));
        var sorted = claims.OrderBy(c => c.ClaimId, StringComparer.Ordinal).ToList();
        for (var i = 1; i < sorted.Count; i++)
            if (string.Equals(sorted[i].ClaimId, sorted[i - 1].ClaimId, StringComparison.Ordinal))
                throw new ArgumentException("Duplicate claim id.", nameof(claims));

        var linked = sorted.Where(c => !string.IsNullOrWhiteSpace(c.EntityKey)).ToList();
        var unlinked = sorted.Where(c => string.IsNullOrWhiteSpace(c.EntityKey)).ToList();

        // normalized subject -> distinct entity keys using it (null key = unresolved bucket)
        var nameOwners = sorted
            .GroupBy(c => NormalizeName(c.Subject), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(c => string.IsNullOrWhiteSpace(c.EntityKey) ? null : c.EntityKey).Distinct().Count());

        var entities = linked.GroupBy(c => c.EntityKey!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Group(g.Key, g.ToList(), nameOwners, resolved: true))
            .ToList();
        return new ClaimChronology(tenant, entities, unlinked.Count == 0 ? null : Group(null, unlinked, nameOwners, resolved: false));
    }

    private static EntityChronology Group(string? key, List<StructuredClaim> members, Dictionary<string, int> nameOwners, bool resolved)
    {
        var duplicateKey = (StructuredClaim c) => (Norm(c.Predicate), c.AsOf);
        var sameSlot = resolved
            ? members.Where(c => c.AsOf is not null).GroupBy(duplicateKey).ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<(string, DateOnly?), List<StructuredClaim>>();

        ChronologyEntry ToEntry(StructuredClaim c)
        {
            var flags = new List<string>();
            string? duplicateOf = null;
            if (c.AsOf is null) flags.Add(Undated);
            if (!resolved) flags.Add(EntityUnresolved);
            if (nameOwners[NormalizeName(c.Subject)] > 1) flags.Add(SimilarName);
            if (resolved && c.AsOf is not null && sameSlot[duplicateKey(c)] is { Count: > 1 } slot)
            {
                var variants = slot.Select(s => (s.Negated, Norm(s.Value))).Distinct().Count();
                if (variants > 1) flags.Add(SameDateDisagreement);
                var same = slot.Where(s => s.Negated == c.Negated && Norm(s.Value) == Norm(c.Value)).ToList();
                if (same.Count > 1)
                {
                    flags.Add(SameEventDuplicate);
                    var first = same[0].ClaimId; // members are already ordered by claim id
                    if (!string.Equals(first, c.ClaimId, StringComparison.Ordinal)) duplicateOf = first;
                }
            }
            flags.Sort(StringComparer.Ordinal);
            return new ChronologyEntry(c.ClaimId, c.EvidenceRef, c.SourceId, c.Predicate, c.Negated, c.Value, c.AsOf, flags, duplicateOf, c.Subject.Trim());
        }

        var dated = members.Where(c => c.AsOf is not null).OrderBy(c => c.AsOf).ThenBy(c => c.ClaimId, StringComparer.Ordinal).Select(ToEntry).ToList();
        var undated = members.Where(c => c.AsOf is null).Select(ToEntry).ToList();
        var subjects = members.Select(c => c.Subject.Trim()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        return new EntityChronology(key, subjects, dated, undated);
    }

    private static string Norm(string? s) => (s ?? string.Empty).Trim().ToLowerInvariant();

    private static string NormalizeName(string s) =>
        new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
