import { LIFECYCLE_STATES, type PublicationQuality, type QualityFailure } from "../api/tenantQuality";

// All API values are rendered as React text children, never as HTML.

export type QualityState =
  | { kind: "loading" }
  | { kind: "error"; failure: QualityFailure }
  | { kind: "loaded"; quality: PublicationQuality };

export function PublicationQualityResult({ state, signInHref }: { state: QualityState; signInHref: string }) {
  if (state.kind === "loading") {
    return (
      <p className="notice-card" role="status">
        Loading quality counts...
      </p>
    );
  }
  if (state.kind === "error") {
    return (
      <p className="notice-card notice-danger" role="alert">
        {state.failure.message}
        {state.failure.kind === "unauthenticated" ? (
          <>
            {" "}
            <a href={signInHref}>Sign in</a>
          </>
        ) : null}
      </p>
    );
  }
  const q = state.quality;
  return (
    <section className="panel" aria-label="Publication quality counts">
      <p>
        As of <time dateTime={q.asOfUtc}>{q.asOfUtc}</time>. Total revisions: <strong>{q.totalRevisions}</strong>.
      </p>
      <table>
        <caption>Revisions by lifecycle state</caption>
        <thead>
          <tr>
            <th scope="col">State</th>
            <th scope="col">Revisions</th>
          </tr>
        </thead>
        <tbody>
          {LIFECYCLE_STATES.map((name) => (
            <tr key={name}>
              <th scope="row">{name}</th>
              <td>{q.byState[name]}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <table>
        <caption>Published revisions that should no longer be served as current</caption>
        <tbody>
          <tr>
            <th scope="row">Needing attention</th>
            <td>{q.publishedNeedingAttention}</td>
          </tr>
          <tr>
            <th scope="row">Evidence not current</th>
            <td>{q.publishedEvidenceNotCurrent}</td>
          </tr>
          <tr>
            <th scope="row">Superseded</th>
            <td>{q.publishedSuperseded}</td>
          </tr>
          <tr>
            <th scope="row">Expired</th>
            <td>{q.publishedExpired}</td>
          </tr>
        </tbody>
      </table>
      <table>
        <caption>Published revisions disclosing a contradiction</caption>
        <tbody>
          <tr>
            <th scope="row">With at least one contradiction disclosure</th>
            <td>{q.publishedDisclosingContradiction}</td>
          </tr>
        </tbody>
      </table>
      <p className="notice-card" role="note">
        Read-only counts for your organization only. A revision can count under more than one reason.
      </p>
    </section>
  );
}
