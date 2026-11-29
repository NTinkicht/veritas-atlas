import { describe, expect, it } from "vitest";
import {
  LIFECYCLE_STATES,
  MalformedQualityResponse,
  classifyQualityFailure,
  parsePublicationQuality,
} from "./tenantQuality";

// SYNTHETIC fixtures only.
const good = {
  asOfUtc: "2027-01-02T03:04:05Z",
  totalRevisions: 11,
  byState: { Draft: 2, Submitted: 1, ChangesRequested: 0, Approved: 1, Published: 5, Withdrawn: 2 },
  publishedNeedingAttention: 3,
  publishedEvidenceNotCurrent: 2,
  publishedSuperseded: 1,
  publishedExpired: 1,
  publishedDisclosingContradiction: 2,
};

describe("publication quality parsing", () => {
  it("accepts a consistent response", () => {
    const q = parsePublicationQuality(good);
    expect(q.byState.Published).toBe(5);
    expect(q.publishedNeedingAttention).toBe(3);
    expect(q.publishedDisclosingContradiction).toBe(2);
    expect(Object.keys(q.byState)).toEqual([...LIFECYCLE_STATES]);
  });

  it("accepts an all-zero response", () => {
    const zero = {
      ...good,
      totalRevisions: 0,
      byState: Object.fromEntries(LIFECYCLE_STATES.map((s) => [s, 0])),
      publishedNeedingAttention: 0,
      publishedEvidenceNotCurrent: 0,
      publishedSuperseded: 0,
      publishedExpired: 0,
      publishedDisclosingContradiction: 0,
    };
    expect(parsePublicationQuality(zero).totalRevisions).toBe(0);
  });

  it.each([
    ["null", null],
    ["array", []],
    ["bad instant", { ...good, asOfUtc: "soon" }],
    ["missing instant", { ...good, asOfUtc: undefined }],
    ["byState missing", { ...good, byState: undefined }],
    ["byState array", { ...good, byState: [] }],
    ["missing a state", { ...good, byState: { ...good.byState, Withdrawn: undefined } }],
    ["extra state", { ...good, byState: { ...good.byState, Archived: 0 } }],
    ["negative count", { ...good, byState: { ...good.byState, Draft: -1 }, totalRevisions: 8 }],
    ["fractional count", { ...good, publishedExpired: 0.5 }],
    ["string count", { ...good, publishedSuperseded: "1" }],
    ["total disagrees with states", { ...good, totalRevisions: 12 }],
    ["attention exceeds published", { ...good, publishedNeedingAttention: 6, publishedEvidenceNotCurrent: 6 }],
    ["disclosure count missing", { ...good, publishedDisclosingContradiction: undefined }],
    ["disclosure count negative", { ...good, publishedDisclosingContradiction: -1 }],
    ["disclosure count fractional", { ...good, publishedDisclosingContradiction: 0.5 }],
    ["disclosure count exceeds published", { ...good, publishedDisclosingContradiction: 6 }],
    ["attention below a component", { ...good, publishedNeedingAttention: 1 }],
  ])("rejects %s whole", (_n, body) => {
    expect(() => parsePublicationQuality(body)).toThrow(MalformedQualityResponse);
  });
});

describe("quality failure classification", () => {
  it("maps statuses to fixed messages without echoing server text", () => {
    const e = (status: number) => Object.assign(new Error("leaked detail"), { status });
    expect(classifyQualityFailure(e(401)).kind).toBe("unauthenticated");
    expect(classifyQualityFailure(e(403)).kind).toBe("forbidden");
    const server = classifyQualityFailure(e(503));
    expect(server.kind).toBe("server");
    expect(server.message).toContain("HTTP 503");
    expect(server.message).not.toContain("leaked");
  });

  it("distinguishes offline from unreachable and flags malformed", () => {
    expect(classifyQualityFailure(new TypeError("fetch"), false).message).toContain("offline");
    expect(classifyQualityFailure(new TypeError("fetch"), true).kind).toBe("offline");
    expect(classifyQualityFailure(new MalformedQualityResponse("x")).kind).toBe("malformed");
  });
});
