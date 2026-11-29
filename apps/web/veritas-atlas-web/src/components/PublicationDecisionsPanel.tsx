import { useEffect, useState } from "react";
import { classifyDecisionFailure, listDecisions, type DecisionFailure, type RevisionDecision } from "../api/publicationDecisions";

// VER-P1-02 (#420): read-only tracked editorial decision history of one publication revision.
// Values render as text. Mount with key={revisionId} so a late response for another revision is dropped.

// refreshKey (the revision lifecycle version) refetches after a transition without remounting.
type Props = { revisionId: string; refreshKey?: number; signInHref: string };

export function PublicationDecisionsPanel({ revisionId, refreshKey = 0, signInHref }: Props) {
  const [items, setItems] = useState<RevisionDecision[] | null>(null);
  const [failure, setFailure] = useState<DecisionFailure | null>(null);
  const [reloads, setReloads] = useState(0);

  useEffect(() => {
    // Effect-local flag: a response from an earlier request can never overwrite a newer one.
    let cancelled = false;
    listDecisions(revisionId).then(
      (data) => {
        if (cancelled) return;
        setItems(data);
        setFailure(null);
      },
      (error) => {
        if (!cancelled) setFailure(classifyDecisionFailure(error, navigator.onLine));
      },
    );
    return () => {
      cancelled = true;
    };
  }, [revisionId, refreshKey, reloads]);

  return (
    <section className="panel" aria-label="Editorial decisions">
      <h2 className="panel-title">Editorial decisions</h2>
      {failure ? (
        <>
          <p className="notice-card notice-danger" role="alert">
            {failure.message}
            {failure.kind === "unauthenticated" ? <> <a href={signInHref}>Sign in</a></> : null}
          </p>
          <button type="button" onClick={() => { setFailure(null); setReloads((n) => n + 1); }}>Reload decisions</button>
        </>
      ) : items === null ? (
        <p className="muted" role="status">Loading decisions...</p>
      ) : items.length === 0 ? (
        <p className="muted">This revision has no recorded decisions.</p>
      ) : (
        <ol>
          {items.map((d) => (
            <li key={d.version}>
              <strong>{d.action}</strong>: {d.fromState} to {d.toState} by {d.actor} ({d.actorRole}){" "}
              <time dateTime={d.occurredAtUtc}>{d.occurredAtUtc}</time>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
