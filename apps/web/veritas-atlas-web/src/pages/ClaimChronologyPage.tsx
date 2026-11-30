import { useRef, useState, type FormEvent } from "react";
import { useLocation } from "react-router-dom";
import { buildClaimChronology, classifyChronologyFailure } from "../api/claimChronology";
import { MAX_CLAIMS, emptyClaim, type ClaimInput } from "../api/claimRelationGraph";
import { AppSurface } from "../components/AppSurface";
import { ChronologyResult, type ChronologyView } from "../components/ClaimChronologyView";

const TEXT_FIELDS: { key: Exclude<keyof ClaimInput, "negated">; label: string }[] = [
  { key: "claimId", label: "Claim id" },
  { key: "evidenceRef", label: "Evidence reference" },
  { key: "sourceId", label: "Source id (optional)" },
  { key: "subject", label: "Subject" },
  { key: "entityKey", label: "Resolved entity key (optional)" },
  { key: "predicate", label: "Predicate" },
  { key: "value", label: "Value (optional)" },
  { key: "asOf", label: "As-of date YYYY-MM-DD (optional)" },
];

export function ClaimChronologyPage() {
  const location = useLocation();
  const [claims, setClaims] = useState<ClaimInput[]>([emptyClaim(), emptyClaim()]);
  const [view, setView] = useState<ChronologyView>({ kind: "idle" });
  const latest = useRef(0);
  const signInHref = `/login?returnTo=${encodeURIComponent(`${location.pathname}${location.search}`)}`;

  const update = (i: number, patch: Partial<ClaimInput>) => setClaims((all) => all.map((c, j) => (j === i ? { ...c, ...patch } : c)));

  function submit(event: FormEvent) {
    event.preventDefault();
    const ticket = ++latest.current;
    setView({ kind: "loading" });
    buildClaimChronology(claims).then(
      (chronology) => ticket === latest.current && setView({ kind: "loaded", chronology }),
      (error) => ticket === latest.current && setView({ kind: "error", failure: classifyChronologyFailure(error, navigator.onLine) }),
    );
  }

  return (
    <AppSurface title="Claim chronology" subtitle="Order structured claims by as-of date per resolved entity, with honest flags for undated claims, similar names, duplicate events and same-date disagreements. Evidence references are not verified here.">
      <form onSubmit={submit}>
        {claims.map((claim, i) => (
          <fieldset key={i}>
            <legend>Claim {i + 1}</legend>
            {TEXT_FIELDS.map(({ key, label }) => (
              <p key={key}>
                <label>
                  {label}{" "}
                  <input value={claim[key]} onChange={(e) => update(i, { [key]: e.target.value })} spellCheck={false} autoComplete="off" />
                </label>
              </p>
            ))}
            <p>
              <label>
                <input type="checkbox" checked={claim.negated} onChange={(e) => update(i, { negated: e.target.checked })} /> Claim is negated
              </label>
            </p>
            {claims.length > 1 ? (
              <button type="button" onClick={() => setClaims((all) => all.filter((_, j) => j !== i))}>
                Remove claim {i + 1}
              </button>
            ) : null}
          </fieldset>
        ))}
        <p>
          <button type="button" disabled={claims.length >= MAX_CLAIMS} onClick={() => setClaims((all) => [...all, emptyClaim()])}>
            Add claim
          </button>{" "}
          <button type="submit">Build chronology</button>
        </p>
      </form>
      <ChronologyResult view={view} signInHref={signInHref} />
    </AppSurface>
  );
}
