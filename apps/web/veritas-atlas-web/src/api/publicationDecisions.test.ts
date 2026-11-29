import { describe, expect, it } from "vitest";
import { MalformedDecisionResponse, classifyDecisionFailure, parseDecisionList } from "./publicationDecisions";

// SYNTHETIC fixtures only.
const row = (extra: Record<string, unknown> = {}) => ({
  version: 2,
  action: "submit",
  fromState: "Draft",
  toState: "Submitted",
  actor: "analyst.one",
  actorRole: "Submitter",
  occurredAtUtc: "2026-11-16T09:00:00Z",
  ...extra,
});

describe("parseDecisionList", () => {
  it("maps the server shape in server order", () => {
    const list = parseDecisionList({ decisions: [row(), row({ version: 3, action: "approve", fromState: "Submitted", toState: "Approved" })] });
    expect(list.map((d) => d.action)).toEqual(["submit", "approve"]);
    expect(list[0]).toEqual(row());
  });
  it("accepts an empty history", () => {
    expect(parseDecisionList({ decisions: [] })).toEqual([]);
  });
  it("rejects the whole list when one row is malformed", () => {
    for (const bad of [row({ version: "2" }), row({ version: -1 }), row({ actor: "" }), row({ toState: undefined }), row({ occurredAtUtc: "nope" })]) {
      expect(() => parseDecisionList({ decisions: [row(), bad] })).toThrow(MalformedDecisionResponse);
    }
    expect(() => parseDecisionList({})).toThrow(MalformedDecisionResponse);
    expect(() => parseDecisionList(null)).toThrow(MalformedDecisionResponse);
  });
});

describe("classifyDecisionFailure", () => {
  it("separates each failure kind", () => {
    expect(classifyDecisionFailure({ status: 401 }).kind).toBe("unauthenticated");
    expect(classifyDecisionFailure({ status: 403 }).kind).toBe("forbidden");
    expect(classifyDecisionFailure({ status: 404 }).kind).toBe("not-found");
    expect(classifyDecisionFailure({ status: 500 }).kind).toBe("server");
    expect(classifyDecisionFailure(new MalformedDecisionResponse("x")).kind).toBe("malformed");
    expect(classifyDecisionFailure(new Error("net"), true).kind).toBe("offline");
    expect(classifyDecisionFailure(new Error("net"), false).message).toContain("offline");
  });
});
