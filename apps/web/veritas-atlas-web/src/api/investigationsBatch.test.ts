import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EVIDENCE_BATCH_MAX, MalformedInvestigationResponse, collectEvidenceBatch, parseBatchLines } from "./investigations";

// SYNTHETIC fixtures only.
const ID = "11111111-1111-4111-8111-111111111111";
const EV1 = "22222222-2222-4222-8222-222222222222";
const EV2 = "33333333-3333-4333-8333-333333333333";
const row = (ev: string, note: string | null = null, inv = ID) => ({
  id: ev.replace(/^2|^3/, "4"), investigationId: inv, evidenceVerificationId: ev, note, collectedBySubject: "analyst-1", createdAtUtc: "2026-11-02T09:00:00Z",
});
const ok = (items: unknown[]) => vi.fn(async () => new Response(JSON.stringify({ items }), { status: 201 }));
const entries = [{ evidenceVerificationId: EV1, note: "why" }, { evidenceVerificationId: EV2, note: "" }];

describe("parseBatchLines", () => {
  it("parses ids with optional notes and ignores blank lines", () => {
    expect(parseBatchLines(`${EV1}   why it matters\r\n\n${EV2}\n`)).toEqual({
      entries: [{ evidenceVerificationId: EV1, note: "why it matters" }, { evidenceVerificationId: EV2, note: "" }],
      errors: [],
    });
  });
  it("reports line-numbered errors for a bad id, nil guid, duplicate id and control-character note", () => {
    const r = parseBatchLines(`nope\n00000000-0000-0000-0000-000000000000\n${EV1}\n${EV1.toUpperCase()}\n${EV2} bad\u0001note`);
    expect(r.errors).toEqual([
      "Line 1: the verified evidence id is not valid.",
      "Line 2: the verified evidence id is not valid.",
      "Line 4: this evidence id already appears earlier in the batch.",
      expect.stringMatching(/^Line 5: the note/),
    ]);
  });
  it("requires at least one entry and at most the server maximum", () => {
    expect(parseBatchLines("  \n").errors).toHaveLength(1);
    const many = Array.from({ length: EVIDENCE_BATCH_MAX + 1 }, (_, i) => `${String(i + 1).padStart(8, "0")}-1111-4111-8111-111111111111`).join("\n");
    expect(parseBatchLines(many).errors).toContain(`A batch holds at most ${EVIDENCE_BATCH_MAX} entries.`);
    expect(parseBatchLines(many.split("\n").slice(0, EVIDENCE_BATCH_MAX).join("\n")).errors).toEqual([]);
  });
});

describe("collectEvidenceBatch", () => {
  beforeEach(() => vi.stubGlobal("localStorage", { getItem: () => null, setItem: () => undefined, removeItem: () => undefined }));
  afterEach(() => vi.unstubAllGlobals());

  it("posts all entries once to the batch path and returns items with the replay count (positive control)", async () => {
    const fetchMock = ok([{ item: row(EV1, "why"), replayed: false }, { item: row(EV2), replayed: true }]);
    vi.stubGlobal("fetch", fetchMock);
    const result = await collectEvidenceBatch(ID, entries);
    expect(result.items.map((i) => i.evidenceVerificationId)).toEqual([EV1, EV2]);
    expect(result.replayed).toBe(1);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toContain(`/api/v1/tenant-investigations/${ID}/evidence-items/batch`);
    expect(init.method).toBe("POST");
    expect(JSON.parse(init.body as string)).toEqual({ items: [{ evidenceVerificationId: EV1, note: "why" }, { evidenceVerificationId: EV2 }] });
  });

  it("never reaches the network for an invalid batch", async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal("fetch", fetchMock);
    await expect(collectEvidenceBatch(ID, [])).rejects.toBeInstanceOf(MalformedInvestigationResponse);
    await expect(collectEvidenceBatch(ID, [entries[0], entries[0]])).rejects.toBeInstanceOf(MalformedInvestigationResponse);
    await expect(collectEvidenceBatch(ID, [{ evidenceVerificationId: "nope", note: "" }])).rejects.toBeInstanceOf(MalformedInvestigationResponse);
    await expect(collectEvidenceBatch(ID, [{ evidenceVerificationId: EV1, note: " padded" }])).rejects.toBeInstanceOf(MalformedInvestigationResponse);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it.each([
    ["a missing item", [{ item: row(EV1), replayed: false }]],
    ["an extra item", [{ item: row(EV1), replayed: false }, { item: row(EV2), replayed: false }, { item: row("55555555-5555-4555-8555-555555555555"), replayed: false }]],
    ["a foreign evidence id", [{ item: row(EV1), replayed: false }, { item: row("55555555-5555-4555-8555-555555555555"), replayed: false }]],
    ["a duplicated evidence id", [{ item: row(EV1), replayed: false }, { item: row(EV1), replayed: false }]],
    ["another investigation", [{ item: row(EV1, null, "99999999-9999-4999-8999-999999999999"), replayed: false }, { item: row(EV2), replayed: false }]],
    ["a non-boolean replayed flag", [{ item: row(EV1), replayed: "no" }, { item: row(EV2), replayed: false }]],
  ])("rejects the whole answer with %s", async (_label, items) => {
    vi.stubGlobal("fetch", ok(items));
    await expect(collectEvidenceBatch(ID, entries)).rejects.toBeInstanceOf(MalformedInvestigationResponse);
  });

  it("surfaces an HTTP refusal without returning items", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({ code: "investigation_closed" }), { status: 409 })));
    await expect(collectEvidenceBatch(ID, entries)).rejects.toMatchObject({ status: 409 });
  });
});
