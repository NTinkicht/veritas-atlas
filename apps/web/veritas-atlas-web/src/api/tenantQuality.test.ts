import { describe, expect, it } from "vitest";
import {
  LIFECYCLE_STATES,
  MalformedQualityResponse,
  classifyQualityFailure,
  classifyRetrievalFailure,
  parsePublicationQuality,
  parseRetrievalReliability,
  parseParseReliability,
  parseResearchCoverage,
  classifyCoverageFailure,
  classifyParseFailure,
} from "./tenantQuality";

// SYNTHETIC fixtures only.
const good = {
  asOfUtc: "2027-01-02T03:04:05Z",
  totalRevisions: 11,
  byState: {
    Draft: 2,
    Submitted: 1,
    ChangesRequested: 0,
    Approved: 1,
    Published: 5,
    Withdrawn: 2,
  },
  publishedNeedingAttention: 3,
  publishedEvidenceNotCurrent: 2,
  publishedSuperseded: 1,
  publishedExpired: 1,
  publishedDisclosingContradiction: 2,
  submittedUnassigned: 1,
  openDisputes: 3,
};

describe("publication quality parsing", () => {
  it("accepts a consistent response", () => {
    const q = parsePublicationQuality(good);
    expect(q.byState.Published).toBe(5);
    expect(q.publishedNeedingAttention).toBe(3);
    expect(q.publishedDisclosingContradiction).toBe(2);
    expect(q.submittedUnassigned).toBe(1);
    expect(q.openDisputes).toBe(3);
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
      submittedUnassigned: 0,
      openDisputes: 0,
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
    [
      "missing a state",
      { ...good, byState: { ...good.byState, Withdrawn: undefined } },
    ],
    ["extra state", { ...good, byState: { ...good.byState, Archived: 0 } }],
    [
      "negative count",
      { ...good, byState: { ...good.byState, Draft: -1 }, totalRevisions: 8 },
    ],
    ["fractional count", { ...good, publishedExpired: 0.5 }],
    ["string count", { ...good, publishedSuperseded: "1" }],
    ["total disagrees with states", { ...good, totalRevisions: 12 }],
    [
      "attention exceeds published",
      { ...good, publishedNeedingAttention: 6, publishedEvidenceNotCurrent: 6 },
    ],
    [
      "disclosure count missing",
      { ...good, publishedDisclosingContradiction: undefined },
    ],
    [
      "disclosure count negative",
      { ...good, publishedDisclosingContradiction: -1 },
    ],
    [
      "disclosure count fractional",
      { ...good, publishedDisclosingContradiction: 0.5 },
    ],
    [
      "disclosure count exceeds published",
      { ...good, publishedDisclosingContradiction: 6 },
    ],
    ["unassigned missing", { ...good, submittedUnassigned: undefined }],
    ["unassigned negative", { ...good, submittedUnassigned: -1 }],
    ["unassigned exceeds submitted", { ...good, submittedUnassigned: 2 }],
    ["disputes missing", { ...good, openDisputes: undefined }],
    ["disputes fractional", { ...good, openDisputes: 0.5 }],
    ["disputes string", { ...good, openDisputes: "3" }],
    ["attention below a component", { ...good, publishedNeedingAttention: 1 }],
  ])("rejects %s whole", (_n, body) => {
    expect(() => parsePublicationQuality(body)).toThrow(
      MalformedQualityResponse,
    );
  });
});

describe("quality failure classification", () => {
  it("maps statuses to fixed messages without echoing server text", () => {
    const e = (status: number) =>
      Object.assign(new Error("leaked detail"), { status });
    expect(classifyQualityFailure(e(401)).kind).toBe("unauthenticated");
    expect(classifyQualityFailure(e(403)).kind).toBe("forbidden");
    const server = classifyQualityFailure(e(503));
    expect(server.kind).toBe("server");
    expect(server.message).toContain("HTTP 503");
    expect(server.message).not.toContain("leaked");
  });

  it("distinguishes offline from unreachable and flags malformed", () => {
    expect(
      classifyQualityFailure(new TypeError("fetch"), false).message,
    ).toContain("offline");
    expect(classifyQualityFailure(new TypeError("fetch"), true).kind).toBe(
      "offline",
    );
    expect(classifyQualityFailure(new MalformedQualityResponse("x")).kind).toBe(
      "malformed",
    );
  });
});

const retrieval = {
  asOfUtc: "2027-01-31T00:00:00Z",
  windowStartUtc: "2027-01-01T00:00:00Z",
  totalAttempts: 10,
  succeeded: 6,
  failed: 4,
  failedByClass: {
    network: 1,
    timeout: 1,
    http_status: 2,
    size_limit: 0,
    policy_denied: 0,
  },
};

describe("retrieval reliability parsing", () => {
  it("accepts a consistent response", () => {
    const r = parseRetrievalReliability(retrieval);
    expect(r.failed).toBe(4);
    expect(r.failedByClass.http_status).toBe(2);
  });

  it.each([
    ["total != succeeded + failed", { ...retrieval, totalAttempts: 11 }],
    [
      "class sum != failed",
      {
        ...retrieval,
        failedByClass: { ...retrieval.failedByClass, network: 2 },
      },
    ],
    [
      "unknown class",
      { ...retrieval, failedByClass: { ...retrieval.failedByClass, other: 0 } },
    ],
    ["missing class", { ...retrieval, failedByClass: { network: 4 } }],
    ["negative count", { ...retrieval, succeeded: -1, totalAttempts: 3 }],
    [
      "window not before as-of",
      { ...retrieval, windowStartUtc: retrieval.asOfUtc },
    ],
    ["bad date", { ...retrieval, asOfUtc: "nope" }],
    ["array", []],
  ])("rejects %s", (_name, body) => {
    expect(() => parseRetrievalReliability(body)).toThrow(
      MalformedQualityResponse,
    );
  });

  it("maps failures to fixed messages", () => {
    expect(
      classifyRetrievalFailure({ status: 403, message: "leak" }).kind,
    ).toBe("admin_only");
    expect(
      classifyRetrievalFailure({ status: 403, message: "leak" }).message,
    ).not.toContain("leak");
    expect(classifyRetrievalFailure({ status: 401 }).kind).toBe(
      "unauthenticated",
    );
    expect(classifyRetrievalFailure({ status: 500 }).kind).toBe("server");
    expect(classifyRetrievalFailure(new Error("x"), false).message).toContain(
      "offline",
    );
  });
});

const parsing = {
  asOfUtc: "2027-01-31T00:00:00Z",
  windowStartUtc: "2027-01-01T00:00:00Z",
  totalRuns: 9,
  parsedUnverified: 5,
  failed: 4,
  failedByClass: {
    unsupported_format: 1,
    malformed: 2,
    oversized: 0,
    parser_error: 1,
  },
};

describe("parse reliability parsing", () => {
  it("accepts a consistent response", () => {
    const r = parseParseReliability(parsing);
    expect(r.failed).toBe(4);
    expect(r.failedByClass.malformed).toBe(2);
  });

  it.each([
    ["total != parsed + failed", { ...parsing, totalRuns: 10 }],
    [
      "class sum != failed",
      {
        ...parsing,
        failedByClass: { ...parsing.failedByClass, malformed: 3 },
      },
    ],
    [
      "unknown class",
      { ...parsing, failedByClass: { ...parsing.failedByClass, other: 0 } },
    ],
    ["missing class", { ...parsing, failedByClass: { malformed: 4 } }],
    ["negative count", { ...parsing, parsedUnverified: -1, totalRuns: 3 }],
    [
      "window not before as-of",
      { ...parsing, windowStartUtc: parsing.asOfUtc },
    ],
    ["bad date", { ...parsing, asOfUtc: "nope" }],
    ["array", []],
  ])("rejects %s", (_name, body) => {
    expect(() => parseParseReliability(body)).toThrow(MalformedQualityResponse);
  });

  it("maps failures to fixed messages", () => {
    const forbidden = classifyParseFailure({ status: 403, message: "leak" });
    expect(forbidden.kind).toBe("admin_only");
    expect(forbidden.message).not.toContain("leak");
    expect(classifyParseFailure({ status: 401 }).kind).toBe("unauthenticated");
    expect(classifyParseFailure({ status: 500 }).kind).toBe("server");
    expect(classifyParseFailure(new Error("x"), false).message).toContain(
      "offline",
    );
  });
});

const coverage = {
  asOfUtc: "2027-01-31T00:00:00Z",
  totalInvestigations: 5,
  investigationsWithEvidence: 3,
  investigationsWithoutEvidence: 2,
  evidenceItems: 7,
};

describe("research coverage parsing", () => {
  it("accepts a consistent response", () => {
    const r = parseResearchCoverage(coverage);
    expect(r.totalInvestigations).toBe(5);
    expect(r.evidenceItems).toBe(7);
  });

  it.each([
    ["total != with + without", { ...coverage, totalInvestigations: 6 }],
    [
      "items below investigations with evidence",
      { ...coverage, evidenceItems: 2 },
    ],
    [
      "negative count",
      {
        ...coverage,
        investigationsWithoutEvidence: -1,
        totalInvestigations: 2,
      },
    ],
    ["fractional count", { ...coverage, evidenceItems: 7.5 }],
    ["extra field", { ...coverage, title: "leak" }],
    ["missing field", { ...coverage, evidenceItems: undefined }],
    ["bad date", { ...coverage, asOfUtc: "nope" }],
    ["array", []],
  ])("rejects %s", (_name, body) => {
    expect(() => parseResearchCoverage(body)).toThrow(MalformedQualityResponse);
  });

  it("maps failures to fixed messages", () => {
    const forbidden = classifyCoverageFailure({ status: 403, message: "leak" });
    expect(forbidden.kind).toBe("admin_only");
    expect(forbidden.message).not.toContain("leak");
    expect(classifyCoverageFailure({ status: 401 }).kind).toBe(
      "unauthenticated",
    );
    expect(classifyCoverageFailure({ status: 500 }).kind).toBe("server");
    expect(classifyCoverageFailure(new Error("x"), false).message).toContain(
      "offline",
    );
  });
});
