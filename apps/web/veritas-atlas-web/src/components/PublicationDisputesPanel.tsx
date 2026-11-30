import { useEffect, useState } from "react";
import { classifyDisputeFailure, listDisputes, type DisputeFailure, type RevisionDispute } from "../api/publicationDisputes";

// VER-P1-02 (#444): read-only tracked disputes of editorial decisions of one publication revision.
// Values render as text. Mount with key={revisionId} so a late response for another revision is dropped.

type Props = { revisionId: string; refreshKey?: number; signInHref: string };

export function PublicationDisputesPanel({ revisionId, refreshKey = 0, signInHref }: Props) {
  const [items, setItems] = useState<RevisionDispute[] | null>(null);
  const [failure, setFailure] = useState<DisputeFailure | null>(null);
  const [reloads, setReloads] = useState(0);

  useEffect(() => {
    let cancelled = false;
    listDisputes(revisionId).then(
      (data) => {
        if (cancelled) return;
        setItems(data);
        setFailure(null);
      },
      (error) => {
        if (!cancelled) setFailure(classifyDisputeFailure(error, navigator.onLine));
      },
    );
    return () => {
      cancelled = true;
    };
  }, [revisionId, refreshKey, reloads]);

  return (
    <section className="panel" aria-label="Decision disputes">
      <h2 className="panel-title">Decision disputes</h2>
      {failure ? (
        <>
          <p className="notice-card notice-danger" role="alert">
            {failure.message}
            {failure.kind === "unauthenticated" ? <> <a href={signInHref}>Sign in</a></> : null}
          </p>
          <button type="button" onClick={() => { setFailure(null); setReloads((n) => n + 1); }}>Reload disputes</button>
        </>
      ) : items === null ? (
        <p className="muted" role="status">Loading disputes...</p>
      ) : items.length === 0 ? (
        <p className="muted">This revision has no recorded disputes.</p>
      ) : (
        <ol>
          {items.map((d) => (
            <li key={d.id}>
              <strong>{d.status}</strong>: decision {d.decisionVersion} disputed by {d.openedBy}{" "}
              <time dateTime={d.openedAtUtc}>{d.openedAtUtc}</time>. Reason: {d.reason}
              {d.status === "Resolved" ? (
                <>
                  {" "}Resolved by {d.resolvedBy}{" "}
                  <time dateTime={d.resolvedAtUtc ?? undefined}>{d.resolvedAtUtc}</time>. Resolution: {d.resolutionNote}
                </>
              ) : null}
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
