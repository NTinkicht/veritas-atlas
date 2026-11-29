// @vitest-environment jsdom
import { cleanup, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { MalformedQualityResponse, type PublicationQuality } from "../api/tenantQuality";
import { PublicationQualityPage } from "./PublicationQualityPage";

// SYNTHETIC fixtures only. The network-facing client is mocked; rendering and failure mapping are real.
const get = vi.hoisted(() => vi.fn());
vi.mock("../api/tenantQuality", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/tenantQuality")>()),
  getPublicationQuality: get,
}));

const quality: PublicationQuality = {
  asOfUtc: "2027-01-02T03:04:05Z",
  totalRevisions: 11,
  byState: { Draft: 2, Submitted: 1, ChangesRequested: 0, Approved: 1, Published: 5, Withdrawn: 2 },
  publishedNeedingAttention: 3,
  publishedEvidenceNotCurrent: 2,
  publishedSuperseded: 1,
  publishedExpired: 1,
  publishedDisclosingContradiction: 2,
};

const httpError = (status: number, message = "server text") => Object.assign(new Error(message), { status });

const setup = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/publication-quality?x=1"]}>
        <PublicationQualityPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

beforeEach(() => get.mockReset());
afterEach(cleanup);

describe("PublicationQualityPage", () => {
  it("renders exactly the server counts as text", async () => {
    get.mockResolvedValue(quality);
    setup();
    const states = await screen.findByRole("table", { name: "Revisions by lifecycle state" });
    expect(within(states).getByRole("row", { name: /Published 5/ })).toBeTruthy();
    expect(within(states).getByRole("row", { name: /Withdrawn 2/ })).toBeTruthy();
    expect(within(states).getByRole("row", { name: /ChangesRequested 0/ })).toBeTruthy();
    const attention = screen.getByRole("table", { name: /no longer be served as current/ });
    expect(within(attention).getByRole("row", { name: /Needing attention 3/ })).toBeTruthy();
    expect(within(attention).getByRole("row", { name: /Evidence not current 2/ })).toBeTruthy();
    const disclosing = screen.getByRole("table", { name: "Published revisions disclosing a contradiction" });
    expect(within(disclosing).getByRole("row", { name: /contradiction disclosure 2/ })).toBeTruthy();
    expect(screen.getByRole("note").textContent).toContain("Read-only");
  });

  it("shows no numbers when the response is malformed", async () => {
    get.mockImplementationOnce(() => Promise.reject(new MalformedQualityResponse("byState")));
    setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("unexpected response");
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("shows the fixed forbidden message on 403 without server text", async () => {
    get.mockImplementationOnce(() => Promise.reject(httpError(403, "leaked detail")));
    setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("Your role may not read");
    expect(alert.textContent).not.toContain("leaked");
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("offers a return-preserving sign-in link on 401", async () => {
    get.mockImplementationOnce(() => Promise.reject(httpError(401)));
    setup();
    const link = await screen.findByRole("link", { name: "Sign in" });
    expect(link.getAttribute("href")).toBe(`/login?returnTo=${encodeURIComponent("/publication-quality?x=1")}`);
  });
});
