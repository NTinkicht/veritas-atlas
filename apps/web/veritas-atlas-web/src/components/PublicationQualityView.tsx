import {
  FAILURE_CLASSES,
  type CoverageFailure,
  type ResearchCoverage,
  LIFECYCLE_STATES,
  PARSE_FAILURE_CLASSES,
  type ParseFailure,
  type ParseReliability,
  type PublicationQuality,
  type QualityFailure,
  type RetrievalFailure,
  type RetrievalReliability,
} from "../api/tenantQuality";

// All API values are rendered as React text children, never as HTML.

export type QualityState =
  | { kind: "loading" }
  | { kind: "error"; failure: QualityFailure }
  | { kind: "loaded"; quality: PublicationQuality };

export function PublicationQualityResult({
  state,
  signInHref,
}: {
  state: QualityState;
  signInHref: string;
}) {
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
        As of <time dateTime={q.asOfUtc}>{q.asOfUtc}</time>. Total revisions:{" "}
        <strong>{q.totalRevisions}</strong>.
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
        <caption>
          Published revisions that should no longer be served as current
        </caption>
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
      <table>
        <caption>Review queue</caption>
        <tbody>
          <tr>
            <th scope="row">Submitted, no reviewer assigned</th>
            <td>{q.submittedUnassigned}</td>
          </tr>
          <tr>
            <th scope="row">Open disputes</th>
            <td>{q.openDisputes}</td>
          </tr>
        </tbody>
      </table>
      <p className="notice-card" role="note">
        Read-only counts for your organization only. A revision can count under
        more than one reason.
      </p>
    </section>
  );
}

export type RetrievalState =
  | { kind: "loading" }
  | { kind: "error"; failure: RetrievalFailure }
  | { kind: "loaded"; reliability: RetrievalReliability };

export function RetrievalReliabilityResult({
  state,
  signInHref,
}: {
  state: RetrievalState;
  signInHref: string;
}) {
  if (state.kind === "loading") {
    return (
      <p className="notice-card" role="status">
        Loading retrieval reliability...
      </p>
    );
  }
  if (state.kind === "error") {
    const admin = state.failure.kind === "admin_only";
    return (
      <p
        className={admin ? "notice-card" : "notice-card notice-danger"}
        role={admin ? "note" : "alert"}
      >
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
  const r = state.reliability;
  return (
    <section className="panel" aria-label="Retrieval reliability counts">
      <h2>Retrieval reliability (last 30 days)</h2>
      <p>
        From <time dateTime={r.windowStartUtc}>{r.windowStartUtc}</time> to{" "}
        <time dateTime={r.asOfUtc}>{r.asOfUtc}</time>.
      </p>
      <table>
        <caption>Fetch attempts by outcome</caption>
        <tbody>
          <tr>
            <th scope="row">Total attempts</th>
            <td>{r.totalAttempts}</td>
          </tr>
          <tr>
            <th scope="row">Succeeded</th>
            <td>{r.succeeded}</td>
          </tr>
          <tr>
            <th scope="row">Failed</th>
            <td>{r.failed}</td>
          </tr>
        </tbody>
      </table>
      <table>
        <caption>Failed fetch attempts by class</caption>
        <tbody>
          {FAILURE_CLASSES.map((name) => (
            <tr key={name}>
              <th scope="row">{name}</th>
              <td>{r.failedByClass[name]}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

export type ParseState =
  | { kind: "loading" }
  | { kind: "error"; failure: ParseFailure }
  | { kind: "loaded"; reliability: ParseReliability };

export function ParseReliabilityResult({
  state,
  signInHref,
}: {
  state: ParseState;
  signInHref: string;
}) {
  if (state.kind === "loading") {
    return (
      <p className="notice-card" role="status">
        Loading parse reliability...
      </p>
    );
  }
  if (state.kind === "error") {
    const admin = state.failure.kind === "admin_only";
    return (
      <p
        className={admin ? "notice-card" : "notice-card notice-danger"}
        role={admin ? "note" : "alert"}
      >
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
  const r = state.reliability;
  return (
    <section className="panel" aria-label="Parse reliability counts">
      <h2>Parse reliability (last 30 days)</h2>
      <p>
        From <time dateTime={r.windowStartUtc}>{r.windowStartUtc}</time> to{" "}
        <time dateTime={r.asOfUtc}>{r.asOfUtc}</time>.
      </p>
      <table>
        <caption>Parse runs by outcome</caption>
        <tbody>
          <tr>
            <th scope="row">Total runs</th>
            <td>{r.totalRuns}</td>
          </tr>
          <tr>
            <th scope="row">Parsed, unverified</th>
            <td>{r.parsedUnverified}</td>
          </tr>
          <tr>
            <th scope="row">Failed</th>
            <td>{r.failed}</td>
          </tr>
        </tbody>
      </table>
      <table>
        <caption>Failed parse runs by class</caption>
        <tbody>
          {PARSE_FAILURE_CLASSES.map((name) => (
            <tr key={name}>
              <th scope="row">{name}</th>
              <td>{r.failedByClass[name]}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="notice-card">
        A parsed run is not verified evidence: no evidence reference is shown or
        implied here.
      </p>
    </section>
  );
}

export type CoverageState =
  | { kind: "loading" }
  | { kind: "error"; failure: CoverageFailure }
  | { kind: "loaded"; coverage: ResearchCoverage };

export function ResearchCoverageResult({
  state,
  signInHref,
}: {
  state: CoverageState;
  signInHref: string;
}) {
  if (state.kind === "loading") {
    return (
      <p className="notice-card" role="status">
        Loading research coverage...
      </p>
    );
  }
  if (state.kind === "error") {
    const admin = state.failure.kind === "admin_only";
    return (
      <p
        className={admin ? "notice-card" : "notice-card notice-danger"}
        role={admin ? "note" : "alert"}
      >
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
  const c = state.coverage;
  return (
    <section className="panel" aria-label="Research coverage counts">
      <h2>Research coverage</h2>
      <p>
        As of <time dateTime={c.asOfUtc}>{c.asOfUtc}</time>.
      </p>
      <table>
        <caption>Investigations by collected evidence</caption>
        <tbody>
          <tr>
            <th scope="row">Total investigations</th>
            <td>{c.totalInvestigations}</td>
          </tr>
          <tr>
            <th scope="row">With collected evidence</th>
            <td>{c.investigationsWithEvidence}</td>
          </tr>
          <tr>
            <th scope="row">Without collected evidence</th>
            <td>{c.investigationsWithoutEvidence}</td>
          </tr>
          <tr>
            <th scope="row">Collected evidence items</th>
            <td>{c.evidenceItems}</td>
          </tr>
        </tbody>
      </table>
    </section>
  );
}
