import { publicationExportUrls } from "../api/publicPublication";

// VER-P1-05 (#424): download links for the citation-preserving exports of an approved publication. Credential-free public
// routes only; renders nothing when the id is not a GUID.
export function PublicationExportLinks({ id }: { id: string }) {
  const urls = publicationExportUrls(id);
  if (!urls) return null;
  return (
    <nav aria-label="Download this publication">
      <ul>
        <li>
          <a href={urls.json} download>
            Download as JSON (machine-readable, with integrity digest)
          </a>
        </li>
        <li>
          <a href={urls.html} download>
            Download as accessible HTML
          </a>
        </li>
      </ul>
    </nav>
  );
}
