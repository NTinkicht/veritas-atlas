import { describe, expect, it } from "vitest";
import { MalformedDisputeResponse, classifyDisputeFailure, parseDisputeList } from "./publicationDisputes";

// SYNTHETIC fixtures only.
const open = (extra: Record<string, unknown> = {}) => ({
  id: "33333333-3333-4333-8333-333333333333", revisionId: "22222222-2222-4222-8222-222222222222", clientKey: "44444444-4444-4444-8444-444444444444",
  decisionVersion: 2, status: "Open", openedBy: "analyst.one", reason: "Wrong evidence", openedAtUtc: "2026-11-16T09:00:00Z",
  resolvedBy: null, resolutionNote: null, resolvedAtUtc: null, ...extra,
});
const resolved = (extra: Record<string, unknown> = {}) =>
  open({ status: "Resolved", resolvedBy: "reviewer.two", resolutionNote: "Checked", resolvedAtUtc: "2026-11-16T10:00:00Z", ...extra });

describe("parseDisputeList", () => {
  it("maps open and resolved rows in server order (positive control)", () => {
    const list = parseDisputeList({ disputes: [open(), resolved({ id: "55555555-5555-4555-8555-555555555555" })] });
    expect(list.map((d) => d.status)).toEqual(["Open", "Resolved"]);
    expect(list[0].resolvedBy).toBeNull();
    expect(list[1].resolutionNote).toBe("Checked");
  });
  it("accepts an empty list", () => {
    expect(parseDisputeList({ disputes: [] })).toEqual([]);
  });
  it("rejects the whole list when one row is malformed", () => {
    const bad = [
      open({ decisionVersion: "2" }), open({ decisionVersion: 0 }), open({ status: "Closed" }), open({ reason: "" }), open({ openedAtUtc: "nope" }),
      resolved({ resolvedBy: null }), resolved({ resolutionNote: "" }), resolved({ resolvedAtUtc: "nope" }),
      open({ resolvedBy: "reviewer.two" }), open({ resolutionNote: "x" }),
    ];
    for (const row of bad) expect(() => parseDisputeList({ disputes: [open(), row] })).toThrow(MalformedDisputeResponse);
    expect(() => parseDisputeList({})).toThrow(MalformedDisputeResponse);
    expect(() => parseDisputeList(null)).toThrow(MalformedDisputeResponse);
  });
});

describe("classifyDisputeFailure", () => {
  it("classifies by status and connectivity", () => {
    expect(classifyDisputeFailure({ status: 401 }).kind).toBe("unauthenticated");
    expect(classifyDisputeFailure({ status: 403 }).kind).toBe("forbidden");
    expect(classifyDisputeFailure({ status: 404 }).kind).toBe("not-found");
    expect(classifyDisputeFailure({ status: 500 }).message).toContain("HTTP 500");
    expect(classifyDisputeFailure(new Error("x"), false).message).toContain("offline");
    expect(classifyDisputeFailure(new MalformedDisputeResponse("x")).kind).toBe("malformed");
  });
});
