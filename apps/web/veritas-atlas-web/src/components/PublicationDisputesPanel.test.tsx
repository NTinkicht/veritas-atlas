// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { PublicationDisputesPanel } from "./PublicationDisputesPanel";

// SYNTHETIC fixtures only. The network client is mocked; the panel wiring is real.
const api = vi.hoisted(() => ({ listDisputes: vi.fn() }));
vi.mock("../api/publicationDisputes", async (o) => ({
  ...(await o<typeof import("../api/publicationDisputes")>()),
  listDisputes: api.listDisputes,
}));

const REV = "22222222-2222-4222-8222-222222222222";
const open = { id: "a", decisionVersion: 2, status: "Open", openedBy: "analyst.one", reason: "<b>Wrong evidence</b>", openedAtUtc: "2026-11-16T09:00:00Z", resolvedBy: null, resolutionNote: null, resolvedAtUtc: null };
const done = { id: "b", decisionVersion: 3, status: "Resolved", openedBy: "analyst.one", reason: "Stale", openedAtUtc: "2026-11-16T09:30:00Z", resolvedBy: "reviewer.two", resolutionNote: "Rechecked", resolvedAtUtc: "2026-11-16T10:00:00Z" };
const setup = (id = REV) => render(<PublicationDisputesPanel key={id} revisionId={id} signInHref="/login" />);

beforeEach(() => api.listDisputes.mockReset().mockResolvedValue([open, done]));
afterEach(cleanup);

describe("PublicationDisputesPanel", () => {
  it("lists open and resolved disputes as text, never as HTML", async () => {
    const { container } = setup();
    await screen.findByText("Rechecked", { exact: false });
    expect(container.querySelector("b")).toBeNull();
    expect(container.textContent).toContain("<b>Wrong evidence</b>");
    const items = screen.getAllByRole("listitem").map((li) => li.textContent ?? "");
    expect(items[0]).toContain("Open: decision 2 disputed by analyst.one");
    expect(items[0]).not.toContain("Resolution:");
    expect(items[1]).toContain("Resolved by reviewer.two");
    expect(items[1]).toContain("Resolution: Rechecked");
    expect(api.listDisputes).toHaveBeenCalledWith(REV);
  });

  it("shows an honest empty state", async () => {
    api.listDisputes.mockResolvedValue([]);
    setup();
    await screen.findByText("This revision has no recorded disputes.");
  });

  it("shows a retryable failure and recovers on reload", async () => {
    api.listDisputes.mockRejectedValueOnce({ status: 500 });
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("HTTP 500");
    fireEvent.click(screen.getByRole("button", { name: "Reload disputes" }));
    await screen.findByText("Rechecked", { exact: false });
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("offers sign-in only for 401 and names the role refusal for 403", async () => {
    api.listDisputes.mockRejectedValueOnce({ status: 401 });
    setup();
    await screen.findByRole("alert");
    expect(screen.getByRole("link", { name: "Sign in" }).getAttribute("href")).toBe("/login");
    cleanup();
    api.listDisputes.mockRejectedValueOnce({ status: 403 });
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("may not read disputes");
    expect(screen.queryByRole("link", { name: "Sign in" })).toBeNull();
  });

  it("shows nothing when the response is malformed", async () => {
    const { MalformedDisputeResponse } = await import("../api/publicationDisputes");
    api.listDisputes.mockRejectedValueOnce(new MalformedDisputeResponse("status"));
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("unexpected response");
    expect(screen.queryByRole("listitem")).toBeNull();
  });

  it("ignores an older response that arrives after a newer refresh", async () => {
    let finishOld!: (v: unknown) => void;
    api.listDisputes.mockImplementationOnce(() => new Promise((res) => { finishOld = res; })).mockResolvedValueOnce([done]);
    const { rerender } = render(<PublicationDisputesPanel revisionId={REV} refreshKey={1} signInHref="/login" />);
    rerender(<PublicationDisputesPanel revisionId={REV} refreshKey={2} signInHref="/login" />);
    await screen.findByText("Rechecked", { exact: false });
    finishOld([open]);
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByText("Wrong evidence", { exact: false })).toBeNull();
  });
});
