import type { RawRetrieval, RawRetrievalsFailure, SourceRevisionStatus } from "../api/tenantRawRetrievals";

// All API text is rendered as React text children, never as HTML.

export type RetrievalsView =
  | { kind: "idle" }
  | { kind: "loading"; sourceKey: string }
  | { kind: "error"; sourceKey: string; failure: RawRetrievalsFailure }
  | { kind: "loaded"; sourceKey: string; retrievals: RawRetrieval[]; revision?: SourceRevisionStatus | null };

const REVISION_TEXT: Record<SourceRevisionStatus["status"], string> = {
  none: "No retrieval is stored, so there is nothing to compare.",
  baseline: "One retrieval is stored: a baseline with nothing to compare yet.",
  unchanged: "The newest two retrievals have the same content digest.",
  changed: "The content digest changed between the newest two retrievals. Review the source; this does not say which version is current.",
};

function RevisionStatusLine({ revision }: { revision: SourceRevisionStatus | null | undefined }) {
  if (revision === undefined) return null;
  if (revision === null) return <p className="muted" role="status">Revision status is unavailable. The retrievals below are unaffected.</p>;
  return (
    <p role="status" aria-label="Revision status">
      <strong>Revision status: {revision.status}.</strong> {REVISION_TEXT[revision.status]}
      {revision.status === "changed" || revision.status === "unchanged" ? (
        <> <span className="muted">newest <code>{revision.latestSha256}</code>, previous <code>{revision.previousSha256}</code>, digest transitions {revision.digestTransitions}</span></>
      ) : null}
    </p>
  );
}

export function RawRetrievalsPanel({
  view, signInHref, onViewRetention,
}: { view: RetrievalsView; signInHref: string; onViewRetention?: (retrievalId: string) => void }) {
  if (view.kind === "idle") return null;
  if (view.kind === "loading") return <p className="notice-card" role="status">Loading raw retrievals...</p>;
  if (view.kind === "error") {
    return (
      <p className="notice-card notice-danger" role="alert">
        {view.failure.message}
        {view.failure.kind === "unauthenticated" ? <> <a href={signInHref}>Sign in</a></> : null}
      </p>
    );
  }
  return (
    <section className="panel" aria-label="Raw retrievals">
      <h2>Raw retrievals for <code>{view.sourceKey}</code> ({view.retrievals.length})</h2>
      <RevisionStatusLine revision={view.revision} />
      {view.retrievals.length === 0 ? (
        <p role="status">No raw retrievals are recorded for this source.</p>
      ) : (
        <ul>
          {view.retrievals.map((r) => (
            <li key={r.id}>
              <code id={`retrieval-${r.id}`}>{r.finalUri}</code>{" "}
              <time dateTime={r.retrievedAtUtc}>{r.retrievedAtUtc}</time>{" "}
              <span>{r.byteLength} bytes</span>{" "}
              <span className="muted">sha256 <code>{r.contentSha256}</code></span>
              {onViewRetention ? (
                <> <button type="button" aria-describedby={`retrieval-${r.id}`} onClick={() => onViewRetention(r.id)}>View retention</button></>
              ) : null}
            </li>
          ))}
        </ul>
      )}
      <p className="notice-card" role="note">
        Read-only metadata of the newest stored retrievals. A raw retrieval is unparsed and is not verified evidence or a citation.
      </p>
    </section>
  );
}
