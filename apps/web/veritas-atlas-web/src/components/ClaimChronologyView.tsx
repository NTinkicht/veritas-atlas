import { describeFlag, type ChronologyEntry, type ClaimChronology, type EntityChronology } from "../api/claimChronology";
import type { GraphFailure } from "../api/claimRelationGraph";

// All API text (ids, subjects, values, evidence references) is rendered as React text children, never as HTML.

export type ChronologyView =
  | { kind: "idle" }
  | { kind: "loading" }
  | { kind: "error"; failure: GraphFailure }
  | { kind: "loaded"; chronology: ClaimChronology };

function Entry({ e }: { e: ChronologyEntry }) {
  return (
    <li>
      <strong>{e.asOf ?? "Undated"}</strong>: {e.subject} {e.negated ? "is not" : "is"} {e.predicate}
      {e.value ? ` ${e.value}` : ""} (claim {e.claimId}, evidence {e.evidenceRef}
      {e.sourceId ? `, source ${e.sourceId}` : ""}).
      {e.duplicateOfClaimId ? ` Same event as claim ${e.duplicateOfClaimId}.` : ""}
      {e.flags.length > 0 ? (
        <ul aria-label={`Uncertainty for claim ${e.claimId}`}>
          {e.flags.map((f) => (
            <li key={f}>{describeFlag(f)}</li>
          ))}
        </ul>
      ) : null}
    </li>
  );
}

function Entity({ entity, heading }: { entity: EntityChronology; heading: string }) {
  return (
    <section aria-label={heading}>
      <h3>{heading}</h3>
      <p className="muted">Subjects: {entity.subjects.join(", ")}</p>
      <ol aria-label={`Timeline for ${heading}`}>
        {entity.entries.map((e) => (
          <Entry key={e.claimId} e={e} />
        ))}
      </ol>
      {entity.undated.length > 0 ? (
        <>
          <h4>Not on the timeline ({entity.undated.length})</h4>
          <ul aria-label={`Undated claims for ${heading}`}>
            {entity.undated.map((e) => (
              <Entry key={e.claimId} e={e} />
            ))}
          </ul>
        </>
      ) : null}
    </section>
  );
}

export function ChronologyResult({ view, signInHref }: { view: ChronologyView; signInHref: string }) {
  if (view.kind === "idle") return null;
  if (view.kind === "loading") return <p className="notice-card" role="status">Building chronology...</p>;
  if (view.kind === "error") {
    return (
      <p className="notice-card notice-danger" role="alert">
        {view.failure.message}
        {view.failure.kind === "unauthenticated" ? <> <a href={signInHref}>Sign in</a></> : null}
      </p>
    );
  }
  const { entities, unlinked } = view.chronology;
  return (
    <section className="panel" aria-label="Claim chronology">
      <h2>Entities ({entities.length})</h2>
      {entities.map((e) => (
        <Entity key={e.entityKey} entity={e} heading={`Entity ${e.entityKey}`} />
      ))}
      {unlinked ? <Entity entity={unlinked} heading="Claims without a resolved entity" /> : null}
      <p className="muted">
        Evidence references are echoed from your input and were not verified. Claims are linked only by the resolved
        entity key you entered, never by similar names. The order describes the as-of dates entered; it does not
        establish which claim is true.
      </p>
    </section>
  );
}
