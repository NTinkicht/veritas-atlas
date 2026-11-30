// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ClaimChronology } from "../api/claimChronology";
import { ClaimChronologyPage } from "./ClaimChronologyPage";

// SYNTHETIC fixtures only. The network-facing builder is mocked; classification and rendering are real.
const build = vi.hoisted(() => vi.fn());
vi.mock("../api/claimChronology", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/claimChronology")>()),
  buildClaimChronology: build,
}));

const one = (claimId: string): ClaimChronology => ({
  entities: [{
    entityKey: "e1", subjects: ["S"], undated: [],
    entries: [{ claimId, evidenceRef: "ev1:x", sourceId: null, predicate: "p", negated: false, value: null, asOf: "2024-01-01", flags: [], duplicateOfClaimId: null, subject: "S" }],
  }],
  unlinked: null,
});
const setup = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/claim-chronology?x=1"]}>
        <ClaimChronologyPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

beforeEach(() => build.mockReset());
afterEach(cleanup);

describe("ClaimChronologyPage", () => {
  it("starts with two claim forms and no result, and can add and remove claims", () => {
    setup();
    expect(screen.getAllByLabelText(/Claim id/)).toHaveLength(2);
    fireEvent.click(screen.getByRole("button", { name: "Add claim" }));
    expect(screen.getAllByLabelText(/Claim id/)).toHaveLength(3);
    fireEvent.click(screen.getByRole("button", { name: "Remove claim 3" }));
    expect(screen.getAllByLabelText(/Claim id/)).toHaveLength(2);
    expect(screen.queryByText(/Entities \(/)).toBeNull();
    expect(build).not.toHaveBeenCalled();
  });

  it("submits entered fields and shows the server chronology", async () => {
    build.mockResolvedValue(one("a"));
    setup();
    fireEvent.change(screen.getAllByLabelText(/Claim id/)[0], { target: { value: "a" } });
    fireEvent.click(screen.getByRole("button", { name: "Build chronology" }));
    expect(build.mock.calls[0][0][0]).toMatchObject({ claimId: "a" });
    expect(await screen.findByText("Entities (1)")).toBeTruthy();
  });

  it("shows an honest error with sign-in on 401 and no timeline", async () => {
    build.mockImplementationOnce(() => Promise.reject({ status: 401 }));
    setup();
    fireEvent.click(screen.getByRole("button", { name: "Build chronology" }));
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("Sign in again");
    expect(alert.querySelector("a")?.getAttribute("href")).toBe("/login?returnTo=%2Fclaim-chronology%3Fx%3D1");
    expect(screen.queryByText(/Entities \(/)).toBeNull();
  });

  it("ignores a stale response when a newer request was submitted", async () => {
    let first!: (c: ClaimChronology) => void;
    build.mockReturnValueOnce(new Promise<ClaimChronology>((r) => (first = r)));
    build.mockResolvedValueOnce(one("new"));
    setup();
    const go = () => fireEvent.click(screen.getByRole("button", { name: "Build chronology" }));
    go();
    go();
    await waitFor(() => expect(screen.getByText(/claim new,/)).toBeTruthy());
    first(one("old"));
    await Promise.resolve();
    expect(screen.queryByText(/claim old,/)).toBeNull();
  });
});
