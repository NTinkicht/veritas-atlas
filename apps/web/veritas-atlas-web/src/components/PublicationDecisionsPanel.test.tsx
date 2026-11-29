// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { PublicationDecisionsPanel } from "./PublicationDecisionsPanel";

// SYNTHETIC fixtures only. The network client is mocked; the panel wiring is real.
const api = vi.hoisted(() => ({ listDecisions: vi.fn() }));
vi.mock("../api/publicationDecisions", async (o) => ({
  ...(await o<typeof import("../api/publicationDecisions")>()),
  listDecisions: api.listDecisions,
}));

const REV = "22222222-2222-4222-8222-222222222222";
const d1 = { version: 2, action: "submit", fromState: "Draft", toState: "Submitted", actor: "<b>analyst.one</b>", actorRole: "Submitter", occurredAtUtc: "2026-11-16T09:00:00Z" };
const d2 = { version: 3, action: "approve", fromState: "Submitted", toState: "Approved", actor: "reviewer.two", actorRole: "Reviewer", occurredAtUtc: "2026-11-16T10:00:00Z" };
const setup = (id = REV) => render(<PublicationDecisionsPanel key={id} revisionId={id} signInHref="/login" />);

beforeEach(() => api.listDecisions.mockReset().mockResolvedValue([d1, d2]));
afterEach(cleanup);

describe("PublicationDecisionsPanel", () => {
  it("lists decisions in server order as text, never as HTML", async () => {
    const { container } = setup();
    await screen.findByText("reviewer.two", { exact: false });
    expect(container.querySelector("b")).toBeNull();
    expect(container.textContent).toContain("<b>analyst.one</b>");
    const items = screen.getAllByRole("listitem").map((li) => li.textContent ?? "");
    expect(items[0]).toContain("submit");
    expect(items[1]).toContain("Submitted to Approved");
    expect(api.listDecisions).toHaveBeenCalledWith(REV);
  });

  it("shows an honest empty state", async () => {
    api.listDecisions.mockResolvedValue([]);
    setup();
    await screen.findByText("This revision has no recorded decisions.");
  });

  it("shows a retryable load failure and recovers on reload", async () => {
    api.listDecisions.mockRejectedValueOnce({ status: 500 });
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("HTTP 500");
    fireEvent.click(screen.getByRole("button", { name: "Reload decisions" }));
    await screen.findByText("reviewer.two", { exact: false });
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("offers a sign-in link only for 401 and names the role refusal for 403", async () => {
    api.listDecisions.mockRejectedValueOnce({ status: 401 });
    setup();
    await screen.findByRole("alert");
    expect(screen.getByRole("link", { name: "Sign in" }).getAttribute("href")).toBe("/login");
    cleanup();
    api.listDecisions.mockRejectedValueOnce({ status: 403 });
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("may not read editorial decisions");
    expect(screen.queryByRole("link", { name: "Sign in" })).toBeNull();
  });

  it("shows nothing when one row is malformed", async () => {
    const { MalformedDecisionResponse } = await import("../api/publicationDecisions");
    api.listDecisions.mockRejectedValueOnce(new MalformedDecisionResponse("actor missing"));
    setup();
    expect((await screen.findByRole("alert")).textContent).toContain("unexpected response");
    expect(screen.queryByRole("listitem")).toBeNull();
  });

  it("drops a late response after the panel moved to another revision", async () => {
    let finish!: (v: unknown) => void;
    api.listDecisions.mockImplementationOnce(() => new Promise((res) => { finish = res; })).mockResolvedValueOnce([d2]);
    const { rerender } = setup();
    rerender(<PublicationDecisionsPanel key="other" revisionId="55555555-5555-4555-8555-555555555555" signInHref="/login" />);
    await screen.findByText("reviewer.two", { exact: false });
    finish([d1]);
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByText("analyst.one", { exact: false })).toBeNull();
  });

  it("ignores an older response that arrives after a newer refresh", async () => {
    let finishOld!: (v: unknown) => void;
    api.listDecisions.mockImplementationOnce(() => new Promise((res) => { finishOld = res; })).mockResolvedValueOnce([d2]);
    const { rerender } = render(<PublicationDecisionsPanel revisionId={REV} refreshKey={1} signInHref="/login" />);
    rerender(<PublicationDecisionsPanel revisionId={REV} refreshKey={2} signInHref="/login" />);
    await screen.findByText("reviewer.two", { exact: false });
    finishOld([d1]);
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByText("analyst.one", { exact: false })).toBeNull();
    expect(screen.getByText("reviewer.two", { exact: false })).toBeTruthy();
  });

  it("ignores an older rejection after a newer refresh succeeded", async () => {
    let failOld!: (e: unknown) => void;
    api.listDecisions.mockImplementationOnce(() => new Promise((_, rej) => { failOld = rej; })).mockResolvedValueOnce([d2]);
    const { rerender } = render(<PublicationDecisionsPanel revisionId={REV} refreshKey={1} signInHref="/login" />);
    rerender(<PublicationDecisionsPanel revisionId={REV} refreshKey={2} signInHref="/login" />);
    await screen.findByText("reviewer.two", { exact: false });
    failOld({ status: 500 });
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByText("reviewer.two", { exact: false })).toBeTruthy();
  });

  it("clears an earlier failure when a refresh succeeds", async () => {
    api.listDecisions.mockRejectedValueOnce({ status: 500 }).mockResolvedValueOnce([d2]);
    const { rerender } = render(<PublicationDecisionsPanel revisionId={REV} refreshKey={1} signInHref="/login" />);
    await screen.findByRole("alert");
    rerender(<PublicationDecisionsPanel revisionId={REV} refreshKey={2} signInHref="/login" />);
    await screen.findByText("reviewer.two", { exact: false });
    expect(screen.queryByRole("alert")).toBeNull();
  });
});
