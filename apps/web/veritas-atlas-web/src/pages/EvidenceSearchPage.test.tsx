// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EvidenceSearchPage } from "./EvidenceSearchPage";

// VER-P0-17 gap 4: fake-clock UI freshness transition. SYNTHETIC fixtures only.
// The network is a fake server that, like the real API (VER-P0-08/09), classifies every hit
// at request time from its own clock and the source policy/revision. The page, the search
// client and the badge rendering are real. If the page reused an earlier result, or styled a
// non-eligible hit as current, these tests fail.

const RETRIEVED_AT = Date.parse("2026-11-02T09:00:00Z");
const MAX_AGE_MS = 24 * 60 * 60 * 1000;
const NUMERIC = { CURRENT: 0, STALE: 1, UNKNOWN: 2, SUPERSEDED: 3 } as const;

type Server = { policyKnown: boolean; superseded: boolean; searchUrls: string[] };
let server: Server;

function classify(now: number): keyof typeof NUMERIC {
  if (!server.policyKnown) return "UNKNOWN";
  if (server.superseded) return "SUPERSEDED";
  // Mirrors SourceFreshness.cs: whole-second floor of the age, CURRENT while age <= max age (inclusive).
  return Math.floor((now - RETRIEVED_AT) / 1000) <= MAX_AGE_MS / 1000 ? "CURRENT" : "STALE";
}

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function fakeFetch(input: RequestInfo | URL): Promise<Response> {
  const url = new URL(String(input), "http://ui.test");
  if (url.pathname === "/api/v1/tenant-evidence/search") {
    server.searchUrls.push(url.search);
    const now = Date.now();
    const label = classify(now);
    const filter = url.searchParams.get("freshness");
    const hit = {
      evidenceRef: "ev1:synthetic/fresh-1",
      sourceUri: "https://example.test/synthetic/1",
      sourceEntryId: "11111111-1111-4111-8111-111111111111",
      jurisdiction: "gb-uk",
      sourceType: "statute",
      attestationState: "Verified",
      retrievedAtUtc: new Date(RETRIEVED_AT).toISOString(),
      freshness: NUMERIC[label],
      freshnessEligible: label === "CURRENT",
      freshnessReason: label === "CURRENT" ? null : `synthetic-${label.toLowerCase()}`,
      freshnessEvaluatedAt: new Date(now).toISOString(),
      parserName: "uk-legislation-xml",
      parserVersion: "1.0.0",
    };
    const results = filter && filter !== label.toLowerCase() ? [] : [hit];
    return Promise.resolve(json({ results, nextCursor: null }));
  }
  if (url.pathname.includes("saved-searches")) return Promise.resolve(json({ items: [] }));
  return Promise.resolve(json({}, 404));
}

const setup = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/evidence-search"]}>
        <EvidenceSearchPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

async function search(expectedRequests: number) {
  fireEvent.submit(screen.getByRole("search", { name: "Evidence search" }));
  await waitFor(() => expect(server.searchUrls).toHaveLength(expectedRequests));
  await waitFor(() => expect(screen.getByRole("button", { name: "Search" }).hasAttribute("disabled")).toBe(false));
}

function badge(): HTMLElement {
  const list = screen.getByRole("list", { name: "Search results" });
  const found = list.querySelector<HTMLElement>(".es-fresh");
  if (!found) throw new Error("no freshness badge rendered");
  return found;
}

function expectBadge(label: string, text: string, current: boolean) {
  const element = badge();
  expect(element.dataset.freshness).toBe(label);
  expect(element.textContent).toBe(text);
  expect(element.classList.contains("es-fresh-current")).toBe(current);
  expect(element.classList.contains("es-fresh-caution")).toBe(!current);
}

beforeEach(() => {
  server = { policyKnown: true, superseded: false, searchUrls: [] };
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.stubGlobal("fetch", vi.fn(fakeFetch));
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("query-time freshness badge across the max-age boundary (fake clock)", () => {
  it("re-searching after the clock crosses max age replaces Current with Stale and denies current styling", async () => {
    vi.setSystemTime(RETRIEVED_AT + MAX_AGE_MS + 999);
    setup();
    fireEvent.change(screen.getByLabelText("Query"), { target: { value: "synthetic statute" } });

    await search(1);
    expectBadge("CURRENT", "Current", true);

    vi.setSystemTime(RETRIEVED_AT + MAX_AGE_MS + 1000);
    await search(2);
    expectBadge("STALE", "Stale", false);
    expect(within(screen.getByRole("list", { name: "Search results" })).queryByText("Current")).toBeNull();

    // The inspector shows the second request's evaluation instant, not the first one's.
    fireEvent.click(screen.getByRole("button", { name: "Inspect citation for ev1:synthetic/fresh-1" }));
    const inspector = screen.getByRole("region", { name: /citation/i });
    expect(within(inspector).getByText(new Date(RETRIEVED_AT + MAX_AGE_MS + 1000).toISOString().replace(".000Z", "Z"))).toBeTruthy();
  });

  it("a CURRENT freshness filter stops matching once the server reclassifies the record as stale", async () => {
    vi.setSystemTime(RETRIEVED_AT + 60_000);
    setup();
    fireEvent.change(screen.getByLabelText("Query"), { target: { value: "synthetic statute" } });
    fireEvent.change(screen.getByLabelText("Freshness"), { target: { value: "CURRENT" } });

    await search(1);
    expectBadge("CURRENT", "Current", true);

    vi.setSystemTime(RETRIEVED_AT + MAX_AGE_MS + 60_000);
    await search(2);
    expect(screen.getByText(/No verified evidence matched/)).toBeTruthy();
    expect(screen.queryByRole("list", { name: "Search results" })).toBeNull();
    for (const request of server.searchUrls) expect(new URLSearchParams(request).get("freshness")).toBe("current");
  });

  it("policy drift and revision drift replace a shown Current badge with Unknown and Superseded", async () => {
    vi.setSystemTime(RETRIEVED_AT + 60_000);
    setup();
    fireEvent.change(screen.getByLabelText("Query"), { target: { value: "synthetic statute" } });

    await search(1);
    expectBadge("CURRENT", "Current", true);

    server.policyKnown = false;
    await search(2);
    expectBadge("UNKNOWN", "Unknown", false);

    server.policyKnown = true;
    server.superseded = true;
    await search(3);
    expectBadge("SUPERSEDED", "Superseded", false);
  });

  it("never sends the browser clock or an evaluation instant to the server", async () => {
    vi.setSystemTime(RETRIEVED_AT + MAX_AGE_MS + 1000);
    setup();
    fireEvent.change(screen.getByLabelText("Query"), { target: { value: "synthetic statute" } });
    await search(1);

    const params = new URLSearchParams(server.searchUrls[0]);
    expect([...params.keys()].sort()).toEqual(["limit", "q"]);
    expectBadge("STALE", "Stale", false);
  });
});
