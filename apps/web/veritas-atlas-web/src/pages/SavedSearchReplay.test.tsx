// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EvidenceSearchPage } from "./EvidenceSearchPage";

// VER-P1-01 (#543): web replay of a saved search. SYNTHETIC fixtures only.
// The API side is proven by SavedSearchReplayEquivalenceTests (#537). Here the real page, panel,
// saved-search parser and search client run against a fake network: applying a saved search and
// searching must send exactly the request a direct search with the same criteria sends, and a saved
// search the page cannot express must never be replayed partially.

type Net = { saved: unknown[]; searchUrls: string[] };
let net: Net;

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function fakeFetch(input: RequestInfo | URL): Promise<Response> {
  const url = new URL(String(input), "http://ui.test");
  if (url.pathname === "/api/v1/tenant-evidence/search") {
    net.searchUrls.push(url.search);
    return Promise.resolve(json({ results: [], nextCursor: null }));
  }
  if (url.pathname === "/api/v1/tenant-saved-searches") return Promise.resolve(json({ items: net.saved }));
  return Promise.resolve(json({}, 404));
}

const savedRow = (extra: Record<string, unknown>) => ({
  id: "11111111-1111-4111-8111-111111111111",
  name: "Synthetic saved",
  query: "synthetic statute",
  sourceEntryId: null,
  jurisdiction: null,
  sourceType: null,
  freshness: null,
  parserName: null,
  parserVersion: null,
  subjectTerm: null,
  createdAtUtc: "2026-11-02T09:00:00Z",
  version: 1,
  ...extra,
});

const setup = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/evidence-search"]}>
        <EvidenceSearchPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

async function submitAndCapture(): Promise<string> {
  const before = net.searchUrls.length;
  fireEvent.submit(screen.getByRole("search", { name: "Evidence search" }));
  await waitFor(() => expect(net.searchUrls).toHaveLength(before + 1));
  return net.searchUrls[before];
}

async function replaySaved(row: Record<string, unknown>): Promise<string> {
  net = { saved: [row], searchUrls: [] };
  setup();
  fireEvent.click(await screen.findByRole("button", { name: `Apply saved search ${String(row.name)}` }));
  const url = await submitAndCapture();
  cleanup();
  return url;
}

async function searchDirectly(q: string, freshness: string, jurisdiction: string, type: string): Promise<string> {
  net = { saved: [], searchUrls: [] };
  setup();
  fireEvent.change(screen.getByLabelText("Query"), { target: { value: q } });
  fireEvent.change(screen.getByLabelText("Freshness"), { target: { value: freshness } });
  fireEvent.change(screen.getByLabelText("Jurisdiction"), { target: { value: jurisdiction } });
  fireEvent.change(screen.getByLabelText("Source type"), { target: { value: type } });
  const url = await submitAndCapture();
  cleanup();
  return url;
}

beforeEach(() => {
  net = { saved: [], searchUrls: [] };
  vi.stubGlobal("fetch", vi.fn(fakeFetch));
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe("saved search web replay equivalence", () => {
  const cases: { wire: string | null; select: string; jurisdiction: string | null; sourceType: string | null }[] = [
    { wire: null, select: "", jurisdiction: null, sourceType: null },
    { wire: "Current", select: "CURRENT", jurisdiction: "gb-uk", sourceType: "statute" },
    { wire: "Stale", select: "STALE", jurisdiction: "gb-uk", sourceType: null },
    { wire: "Unknown", select: "UNKNOWN", jurisdiction: null, sourceType: "statute" },
    { wire: "Superseded", select: "SUPERSEDED", jurisdiction: "fr", sourceType: "decree" },
  ];

  it("applying a saved search sends exactly the request of a direct search with the same criteria", async () => {
    for (const c of cases) {
      const replayed = await replaySaved(savedRow({ freshness: c.wire, jurisdiction: c.jurisdiction, sourceType: c.sourceType }));
      const direct = await searchDirectly("synthetic statute", c.select, c.jurisdiction ?? "", c.sourceType ?? "");
      expect(replayed, JSON.stringify(c)).toBe(direct);
      // Positive control: the replayed request really carries every saved criterion, not an empty default.
      const params = new URLSearchParams(replayed);
      expect(params.get("q")).toBe("synthetic statute");
      expect(params.get("freshness")).toBe(c.wire === null ? null : c.wire.toLowerCase());
      expect(params.get("jurisdiction")).toBe(c.jurisdiction);
      expect(params.get("type")).toBe(c.sourceType);
    }
  });

  it("applying a saved search replaces criteria left in the form instead of merging them", async () => {
    net = { saved: [savedRow({ name: "Plain", query: "plain query" })], searchUrls: [] };
    setup();
    fireEvent.change(screen.getByLabelText("Query"), { target: { value: "leftover" } });
    fireEvent.change(screen.getByLabelText("Freshness"), { target: { value: "STALE" } });
    fireEvent.change(screen.getByLabelText("Jurisdiction"), { target: { value: "xx" } });
    fireEvent.change(screen.getByLabelText("Source type"), { target: { value: "yy" } });
    fireEvent.click(await screen.findByRole("button", { name: "Apply saved search Plain" }));
    const params = new URLSearchParams(await submitAndCapture());
    expect(params.get("q")).toBe("plain query");
    for (const key of ["freshness", "jurisdiction", "type"]) expect(params.has(key), key).toBe(false);
  });

  it("never replays a saved search whose criteria the page cannot express", async () => {
    for (const extra of [
      { sourceEntryId: "22222222-2222-4222-8222-222222222222" },
      { parserName: "uk-legislation-xml" },
      { parserVersion: "1.0.0" },
      { subjectTerm: "planning" },
      { freshness: "Bogus" },
    ]) {
      net = { saved: [savedRow({ name: "Partial", ...extra })], searchUrls: [] };
      setup();
      expect(await screen.findByText("Uses criteria this page cannot apply.")).toBeTruthy();
      expect(screen.queryByRole("button", { name: "Apply saved search Partial" })).toBeNull();
      expect((screen.getByLabelText("Query") as HTMLInputElement).value).toBe("");
      expect(net.searchUrls).toHaveLength(0);
      cleanup();
    }
  });
});
