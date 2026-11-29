// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { CollectedEvidenceItem, Investigation } from "../api/investigations";
import { BatchCollectEvidenceForm } from "./BatchCollectEvidenceForm";

// SYNTHETIC fixtures only. The network-facing client call is mocked; parsing and rendering are real.
const api = vi.hoisted(() => ({ collectEvidenceBatch: vi.fn() }));
vi.mock("../api/investigations", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/investigations")>()), ...api }));

const inv: Investigation = { id: "11111111-1111-4111-8111-111111111111", title: "Inquiry", createdBySubject: "analyst-1", createdAtUtc: "2026-11-02T09:00:00Z", state: "open", version: 0 };
const EV1 = "22222222-2222-4222-8222-222222222222";
const EV2 = "33333333-3333-4333-8333-333333333333";
const mk = (ev: string): CollectedEvidenceItem => ({ id: "44444444-4444-4444-8444-444444444444", evidenceVerificationId: ev, note: null, collectedBySubject: "analyst-1", createdAtUtc: "2026-11-02T09:00:00Z" });

const onImported = vi.fn();
const setup = (investigation: Investigation = inv, ready = true) =>
  render(<BatchCollectEvidenceForm investigation={investigation} ready={ready} signInHref="/login" onImported={onImported} />);
const box = () => screen.getByLabelText(/Verified evidence ids/) as HTMLTextAreaElement;
const button = () => screen.getByRole("button", { name: /Import evidence|Importing/ }) as HTMLButtonElement;
const type = (value: string) => fireEvent.change(box(), { target: { value } });

beforeEach(() => {
  api.collectEvidenceBatch.mockReset();
  onImported.mockReset();
});
afterEach(cleanup);

describe("BatchCollectEvidenceForm", () => {
  it("imports valid lines, reports counts, clears the field and hands the result up", async () => {
    const result = { items: [mk(EV1), mk(EV2)], replayed: 1 };
    api.collectEvidenceBatch.mockResolvedValue(result);
    setup();
    type(`${EV1} why\n${EV2}`);
    fireEvent.click(button());
    await waitFor(() => expect(onImported).toHaveBeenCalledWith(result));
    expect(api.collectEvidenceBatch).toHaveBeenCalledWith(inv.id, [
      { evidenceVerificationId: EV1, note: "why" },
      { evidenceVerificationId: EV2, note: "" },
    ]);
    expect(screen.getByText("1 imported, 1 already collected.")).toBeTruthy();
    expect(box().value).toBe("");
  });

  it("blocks an invalid batch, shows line-numbered errors and sends nothing", () => {
    setup();
    type(`${EV1}\nnope`);
    expect(screen.getByText("Line 2: the verified evidence id is not valid.")).toBeTruthy();
    expect(button().disabled).toBe(true);
    fireEvent.submit(screen.getByRole("form", { name: "Import verified evidence in a batch" }));
    expect(api.collectEvidenceBatch).not.toHaveBeenCalled();
  });

  it("is disabled for a closed investigation and until the board has loaded", () => {
    setup({ ...inv, state: "closed" });
    type(EV1);
    expect(button().disabled).toBe(true);
    cleanup();
    setup(inv, false);
    type(EV1);
    expect(button().disabled).toBe(true);
    expect(screen.getByRole("status").textContent).toMatch(/once the collected evidence has loaded/);
  });

  it("shows a server refusal, keeps the text and does not change the board", async () => {
    api.collectEvidenceBatch.mockRejectedValue({ status: 403 });
    setup();
    type(EV1);
    fireEvent.click(button());
    await screen.findByRole("alert");
    expect(onImported).not.toHaveBeenCalled();
    expect(box().value).toBe(EV1);
  });

  it("ignores a second submit while one is in flight", async () => {
    let resolve!: (v: unknown) => void;
    api.collectEvidenceBatch.mockReturnValue(new Promise((r) => (resolve = r)));
    setup();
    type(EV1);
    const form = screen.getByRole("form", { name: "Import verified evidence in a batch" });
    fireEvent.submit(form);
    fireEvent.submit(form);
    expect(api.collectEvidenceBatch).toHaveBeenCalledTimes(1);
    resolve({ items: [mk(EV1)], replayed: 0 });
    await waitFor(() => expect(onImported).toHaveBeenCalledTimes(1));
  });
});
