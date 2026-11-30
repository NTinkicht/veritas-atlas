import { describe, expect, it } from "vitest";
import { MalformedChronologyResponse, classifyChronologyFailure, describeFlag, parseChronologyResponse, FLAGS } from "./claimChronology";

// SYNTHETIC fixtures only. Mirrors the camelCase JSON of POST /api/v1/tenant-claims/chronology.
const entry = (claimId: string, over: Record<string, unknown> = {}) => ({
  claimId, evidenceRef: `ev1:${claimId}`, sourceId: null, predicate: "p", negated: false, value: "v",
  asOf: "2024-01-01", flags: [], duplicateOfClaimId: null, subject: "S", ...over,
});
const entity = (entries: unknown[], undated: unknown[] = [], entityKey: string | null = "e1") => ({ entityKey, subjects: ["S"], entries, undated });
const ok = (entities: unknown[], unlinked: unknown = null, verified: unknown = false) => ({
  evidenceVerified: verified, chronology: { tenantId: "t", entities, unlinked },
});

describe("parseChronologyResponse", () => {
  it("accepts a well-formed response and keeps flags", () => {
    const r = parseChronologyResponse(
      ok([entity([entry("a", { flags: ["same_event_duplicate"] }), entry("b", { duplicateOfClaimId: "a" })], [entry("c", { asOf: null, flags: ["undated"] })])]),
      ["a", "b", "c"],
    );
    expect(r.entities[0].entries[0].flags).toEqual(["same_event_duplicate"]);
    expect(r.entities[0].entries[1].duplicateOfClaimId).toBe("a");
    expect(r.entities[0].undated[0].asOf).toBeNull();
    expect(r.unlinked).toBeNull();
  });

  it("accepts an unlinked bucket with a null entity key", () => {
    const r = parseChronologyResponse(ok([], entity([], [entry("a", { asOf: null })], null)), ["a"]);
    expect(r.unlinked?.entityKey).toBeNull();
  });

  it.each([
    ["evidenceVerified true", ok([entity([entry("a")])], null, true), ["a"]],
    ["unknown flag", ok([entity([entry("a", { flags: ["resolved_truth"] })])]), ["a"]],
    ["missing claim", ok([entity([entry("a")])]), ["a", "b"]],
    ["extra claim", ok([entity([entry("a"), entry("b")])]), ["a"]],
    ["dated entry in undated list", ok([entity([], [entry("a")])]), ["a"]],
    ["undated entry on the timeline", ok([entity([entry("a", { asOf: null })])]), ["a"]],
    ["bad date", ok([entity([entry("a", { asOf: "01/02/2024" })])]), ["a"]],
    ["null key on a linked entity", ok([entity([entry("a")], [], null)]), ["a"]],
    ["key on the unlinked bucket", ok([], entity([entry("a")], [], "e1")), ["a"]],
    ["duplicate of unknown claim", ok([entity([entry("a", { duplicateOfClaimId: "zzz" })])]), ["a"]],
    ["non-boolean negated", ok([entity([entry("a", { negated: "no" })])]), ["a"]],
    ["no chronology", { evidenceVerified: false }, ["a"]],
    ["not an object", null, ["a"]],
  ])("rejects the whole response: %s", (_name, raw, ids) => {
    expect(() => parseChronologyResponse(raw, ids)).toThrow(MalformedChronologyResponse);
  });
});

describe("flag text and failures", () => {
  it("describes every known flag in words", () => {
    for (const f of FLAGS) expect(describeFlag(f).length).toBeGreaterThan(10);
  });
  it("names the chronology service in failures and keeps malformed responses distinct", () => {
    expect(classifyChronologyFailure({ status: 500 }).message).toContain("The chronology service failed (HTTP 500)");
    expect(classifyChronologyFailure({ status: 403 }).message).toContain("build a chronology");
    expect(classifyChronologyFailure({ status: 401 }).kind).toBe("unauthenticated");
    expect(classifyChronologyFailure(new MalformedChronologyResponse("x")).kind).toBe("malformed");
    expect(classifyChronologyFailure(new Error("net"), false).message).toContain("offline");
  });
});
