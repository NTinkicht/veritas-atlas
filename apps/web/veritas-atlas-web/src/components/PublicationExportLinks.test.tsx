import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { publicationExportUrls } from "../api/publicPublication";
import { PublicationExportLinks } from "./PublicationExportLinks";

const ID = "11111111-1111-4111-8111-111111111111";

describe("PublicationExportLinks", () => {
  it("links exactly the two public export routes for the id", () => {
    const html = renderToStaticMarkup(<PublicationExportLinks id={ID} />);
    expect(html).toContain(`/api/v1/public/publications/${ID}/export"`);
    expect(html).toContain(`/api/v1/public/publications/${ID}/export.html"`);
    expect(html).toContain('aria-label="Download this publication"');
    expect(html).not.toMatch(/login|dashboard|investigations|publication-revisions|token/i);
  });

  it("lowercases the id in the URL", () => {
    expect(publicationExportUrls(ID.toUpperCase())?.json).toContain(ID);
  });

  it("renders nothing for a non-GUID id (positive control above)", () => {
    expect(renderToStaticMarkup(<PublicationExportLinks id="../admin" />)).toBe("");
    expect(publicationExportUrls("../admin")).toBeNull();
    expect(publicationExportUrls("")).toBeNull();
  });
});
