import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { ChronologyResult, type ChronologyView } from "./ClaimChronologyView";
import type { ChronologyEntry, ClaimChronology } from "../api/claimChronology";

// SYNTHETIC fixtures only.
const show = (view: ChronologyView) => renderToStaticMarkup(<ChronologyResult view={view} signInHref="/login?returnTo=%2Fclaim-chronology" />);
const entry = (claimId: string, over: Partial<ChronologyEntry> = {}): ChronologyEntry => ({
  claimId, evidenceRef: `ev1:${claimId}`, sourceId: "s1", predicate: "employed by", negated: false, value: "Acme",
  asOf: "2024-01-01", flags: [], duplicateOfClaimId: null, subject: "Jo Smith", ...over,
});
const chronology = (over: Partial<ClaimChronology> = {}): ClaimChronology => ({
  entities: [{ entityKey: "e1", subjects: ["Jo Smith"], entries: [entry("a")], undated: [] }], unlinked: null, ...over,
});

describe("ChronologyResult", () => {
  it("shows nothing before a request", () => expect(show({ kind: "idle" })).toBe(""));

  it("shows a dated entry with attribution and the not-verified disclaimer", () => {
    const html = show({ kind: "loaded", chronology: chronology() });
    expect(html).toContain("2024-01-01");
    expect(html).toContain("claim a, evidence ev1:a, source s1");
    expect(html).toContain("were not verified");
    expect(html).toContain("Entity e1");
  });

  it("shows each uncertainty flag in words and the duplicate pointer", () => {
    const html = show({
      kind: "loaded",
      chronology: chronology({
        entities: [{
          entityKey: "e1", subjects: ["Jo Smith"], undated: [],
          entries: [
            entry("a", { flags: ["same_date_disagreement", "same_event_duplicate"] }),
            entry("b", { flags: ["same_event_duplicate", "similar_name_other_entity"], duplicateOfClaimId: "a" }),
          ],
        }],
      }),
    });
    expect(html).toContain("Claims for the same date disagree");
    expect(html).toContain("Both are kept");
    expect(html).toContain("They were not merged");
    expect(html).toContain("Same event as claim a.");
  });

  it("keeps undated and unresolved-entity claims off the timeline in their own sections", () => {
    const html = show({
      kind: "loaded",
      chronology: chronology({
        entities: [{ entityKey: "e1", subjects: ["Jo"], entries: [], undated: [entry("u", { asOf: null, flags: ["undated"] })] }],
        unlinked: { entityKey: null, subjects: ["Jo"], entries: [entry("x", { flags: ["entity_unresolved"] })], undated: [] },
      }),
    });
    expect(html).toContain("Not on the timeline (1)");
    expect(html).toContain("Undated");
    expect(html).toContain("Claims without a resolved entity");
    expect(html).toContain("No resolved entity");
  });

  it("renders server text as text, never as HTML", () => {
    const html = show({ kind: "loaded", chronology: chronology({ entities: [{ entityKey: "e1", subjects: ["x"], undated: [], entries: [entry("a", { subject: "<img src=x onerror=alert(1)>" })] }] }) });
    expect(html).not.toContain("<img");
    expect(html).toContain("&lt;img");
  });

  it("shows an alert with a sign-in link on 401 and no timeline", () => {
    const html = show({ kind: "error", failure: { kind: "unauthenticated", message: "Your session has ended." } });
    expect(html).toContain('role="alert"');
    expect(html).toContain('href="/login?returnTo=%2Fclaim-chronology"');
    expect(html).not.toContain("Entities (");
  });
});
