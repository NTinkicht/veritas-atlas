// @vitest-environment jsdom
import { cleanup, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  MalformedQualityResponse,
  type ParseReliability,
  type PublicationQuality,
  type ResearchCoverage,
  type RetrievalReliability,
} from "../api/tenantQuality";
import { PublicationQualityPage } from "./PublicationQualityPage";

// SYNTHETIC fixtures only. The network-facing client is mocked; rendering and failure mapping are real.
const get = vi.hoisted(() => vi.fn());
const getRetrieval = vi.hoisted(() => vi.fn());
const getParsing = vi.hoisted(() => vi.fn());
const getCoverage = vi.hoisted(() => vi.fn());
vi.mock("../api/tenantQuality", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/tenantQuality")>()),
  getPublicationQuality: get,
  getRetrievalReliability: getRetrieval,
  getParseReliability: getParsing,
  getResearchCoverage: getCoverage,
}));

const quality: PublicationQuality = {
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

const httpError = (status: number, message = "server text") =>
  Object.assign(new Error(message), { status });

const setup = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/publication-quality?x=1"]}>
        <PublicationQualityPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

const reliability: RetrievalReliability = {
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

const parsing: ParseReliability = {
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

const coverage: ResearchCoverage = {
  asOfUtc: "2027-01-31T00:00:00Z",
  totalInvestigations: 5,
  investigationsWithEvidence: 3,
  investigationsWithoutEvidence: 2,
  evidenceItems: 7,
};

beforeEach(() => {
  getCoverage.mockReset();
  getCoverage.mockResolvedValue(coverage);
  get.mockReset();
  getRetrieval.mockReset();
  getParsing.mockReset();
  getParsing.mockResolvedValue(parsing);
  getRetrieval.mockResolvedValue(reliability);
});
afterEach(cleanup);

describe("PublicationQualityPage", () => {
  it("renders exactly the server counts as text", async () => {
    get.mockResolvedValue(quality);
    setup();
    const states = await screen.findByRole("table", {
      name: "Revisions by lifecycle state",
    });
    expect(
      within(states).getByRole("row", { name: /Published 5/ }),
    ).toBeTruthy();
    expect(
      within(states).getByRole("row", { name: /Withdrawn 2/ }),
    ).toBeTruthy();
    expect(
      within(states).getByRole("row", { name: /ChangesRequested 0/ }),
    ).toBeTruthy();
    const attention = screen.getByRole("table", {
      name: /no longer be served as current/,
    });
    expect(
      within(attention).getByRole("row", { name: /Needing attention 3/ }),
    ).toBeTruthy();
    expect(
      within(attention).getByRole("row", { name: /Evidence not current 2/ }),
    ).toBeTruthy();
    const queue = screen.getByRole("table", { name: "Review queue" });
    expect(
      within(queue).getByRole("row", {
        name: /Submitted, no reviewer assigned 1/,
      }),
    ).toBeTruthy();
    expect(
      within(queue).getByRole("row", { name: /Open disputes 3/ }),
    ).toBeTruthy();
    const disclosing = screen.getByRole("table", {
      name: "Published revisions disclosing a contradiction",
    });
    expect(
      within(disclosing).getByRole("row", {
        name: /contradiction disclosure 2/,
      }),
    ).toBeTruthy();
    expect(screen.getByRole("note").textContent).toContain("Read-only");
  });

  it("shows no numbers when the response is malformed", async () => {
    get.mockImplementationOnce(() =>
      Promise.reject(new MalformedQualityResponse("byState")),
    );
    setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("unexpected response");
    expect(
      screen.queryByRole("table", { name: "Revisions by lifecycle state" }),
    ).toBeNull();
  });

  it("shows the fixed forbidden message on 403 without server text", async () => {
    get.mockImplementationOnce(() =>
      Promise.reject(httpError(403, "leaked detail")),
    );
    setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("Your role may not read");
    expect(alert.textContent).not.toContain("leaked");
    expect(
      screen.queryByRole("table", { name: "Revisions by lifecycle state" }),
    ).toBeNull();
  });

  it("offers a return-preserving sign-in link on 401", async () => {
    get.mockImplementationOnce(() => Promise.reject(httpError(401)));
    setup();
    const link = await screen.findByRole("link", { name: "Sign in" });
    expect(link.getAttribute("href")).toBe(
      `/login?returnTo=${encodeURIComponent("/publication-quality?x=1")}`,
    );
  });

  it("renders exactly the server retrieval counts", async () => {
    get.mockResolvedValue(quality);
    setup();
    const outcome = await screen.findByRole("table", {
      name: "Fetch attempts by outcome",
    });
    expect(
      within(outcome).getByRole("row", { name: /Total attempts 10/ }),
    ).toBeTruthy();
    expect(within(outcome).getByRole("row", { name: /Failed 4/ })).toBeTruthy();
    const classes = screen.getByRole("table", {
      name: "Failed fetch attempts by class",
    });
    expect(
      within(classes).getByRole("row", { name: /http_status 2/ }),
    ).toBeTruthy();
    expect(
      within(classes).getByRole("row", { name: /size_limit 0/ }),
    ).toBeTruthy();
  });

  it("shows a fixed admin-only note on retrieval 403 while publication counts still render", async () => {
    get.mockResolvedValue(quality);
    getRetrieval.mockImplementationOnce(() =>
      Promise.reject(httpError(403, "leaked detail")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    const note = await screen.findByText(/admins only/);
    expect(note.textContent).not.toContain("leaked");
    expect(
      screen.queryByRole("table", { name: "Fetch attempts by outcome" }),
    ).toBeNull();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("shows no retrieval numbers when that response is malformed, publication counts unaffected", async () => {
    get.mockResolvedValue(quality);
    getRetrieval.mockImplementationOnce(() =>
      Promise.reject(new MalformedQualityResponse("totalAttempts")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("unexpected response");
    expect(
      screen.queryByRole("table", { name: "Fetch attempts by outcome" }),
    ).toBeNull();
  });

  it("renders exactly the server parse counts without implying verification", async () => {
    get.mockResolvedValue(quality);
    setup();
    const outcome = await screen.findByRole("table", {
      name: "Parse runs by outcome",
    });
    expect(
      within(outcome).getByRole("row", { name: /Total runs 9/ }),
    ).toBeTruthy();
    expect(
      within(outcome).getByRole("row", { name: /Parsed, unverified 5/ }),
    ).toBeTruthy();
    const classes = screen.getByRole("table", {
      name: "Failed parse runs by class",
    });
    expect(
      within(classes).getByRole("row", { name: /malformed 2/ }),
    ).toBeTruthy();
    expect(
      within(classes).getByRole("row", { name: /oversized 0/ }),
    ).toBeTruthy();
    expect(
      screen.getByText(/A parsed run is not verified evidence/),
    ).toBeTruthy();
  });

  it("shows a fixed admin-only note on parse 403 while other counts still render", async () => {
    get.mockResolvedValue(quality);
    getParsing.mockImplementationOnce(() =>
      Promise.reject(httpError(403, "leaked detail")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    await screen.findByRole("table", { name: "Fetch attempts by outcome" });
    const note = await screen.findByText(
      /Parse reliability counts are visible/,
    );
    expect(note.textContent).not.toContain("leaked");
    expect(
      screen.queryByRole("table", { name: "Parse runs by outcome" }),
    ).toBeNull();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("shows no parse numbers when that response is malformed", async () => {
    get.mockResolvedValue(quality);
    getParsing.mockImplementationOnce(() =>
      Promise.reject(new MalformedQualityResponse("totalRuns")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("unexpected response");
    expect(
      screen.queryByRole("table", { name: "Parse runs by outcome" }),
    ).toBeNull();
  });

  it("renders exactly the server coverage counts", async () => {
    get.mockResolvedValue(quality);
    setup();
    const table = await screen.findByRole("table", {
      name: "Investigations by collected evidence",
    });
    expect(
      within(table).getByRole("row", { name: /Total investigations 5/ }),
    ).toBeTruthy();
    expect(
      within(table).getByRole("row", { name: /With collected evidence 3/ }),
    ).toBeTruthy();
    expect(
      within(table).getByRole("row", { name: /Without collected evidence 2/ }),
    ).toBeTruthy();
    expect(
      within(table).getByRole("row", { name: /Collected evidence items 7/ }),
    ).toBeTruthy();
  });

  it("shows a fixed admin-only note on coverage 403 while other counts still render", async () => {
    get.mockResolvedValue(quality);
    getCoverage.mockImplementationOnce(() =>
      Promise.reject(httpError(403, "leaked detail")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    const note = await screen.findByText(
      /Research coverage counts are visible/,
    );
    expect(note.textContent).not.toContain("leaked");
    expect(
      screen.queryByRole("table", {
        name: "Investigations by collected evidence",
      }),
    ).toBeNull();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("shows no coverage numbers when that response is malformed", async () => {
    get.mockResolvedValue(quality);
    getCoverage.mockImplementationOnce(() =>
      Promise.reject(new MalformedQualityResponse("totalInvestigations")),
    );
    setup();
    await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("unexpected response");
    expect(
      screen.queryByRole("table", {
        name: "Investigations by collected evidence",
      }),
    ).toBeNull();
  });
});
