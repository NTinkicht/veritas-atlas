import { useRef, useState } from "react";
import {
  EVIDENCE_BATCH_MAX,
  classifyInvestigationFailure,
  collectEvidenceBatch,
  parseBatchLines,
  type BatchCollectResult,
  type Investigation,
  type InvestigationFailure,
} from "../api/investigations";
import { FailureNotice } from "./InvestigationBoardView";

// VER-P1-01: import several verified evidence records into the open investigation in one all-or-nothing,
// idempotent request. The server is the authority (author role, share, closed state, unknown or foreign ids);
// the board changes only from a server success and every refusal is shown.

type Props = {
  investigation: Investigation;
  /** False until the collected-evidence list was read, so an import is never lost behind a pending read. */
  ready: boolean;
  signInHref: string;
  onImported: (result: BatchCollectResult) => void;
};

export function BatchCollectEvidenceForm(props: Props) {
  return <BatchBody key={props.investigation.id} {...props} />;
}

function BatchBody({ investigation, ready, signInHref, onImported }: Props) {
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<InvestigationFailure | null>(null);
  const [summary, setSummary] = useState<string | null>(null);
  const inFlight = useRef(false);
  const closed = investigation.state === "closed";
  const parsed = parseBatchLines(text);
  const showErrors = text.trim().length > 0 && parsed.errors.length > 0;
  const valid = parsed.errors.length === 0;

  function submit() {
    if (closed || !ready || busy || inFlight.current || !valid) return;
    inFlight.current = true;
    const submitted = text;
    setBusy(true);
    setNotice(null);
    setSummary(null);
    collectEvidenceBatch(investigation.id, parsed.entries).then(
      (result) => {
        inFlight.current = false;
        setBusy(false);
        setText((now) => (now === submitted ? "" : now));
        setSummary(`${result.items.length - result.replayed} imported, ${result.replayed} already collected.`);
        onImported(result);
      },
      (error) => {
        inFlight.current = false;
        setBusy(false);
        setNotice(classifyInvestigationFailure(error, navigator.onLine));
      },
    );
  }

  return (
    <form
      aria-label="Import verified evidence in a batch"
      onSubmit={(event) => {
        event.preventDefault();
        submit();
      }}
    >
      <h3>Batch import verified evidence</h3>
      {closed ? <p className="muted">Reopen the investigation to import evidence.</p> : null}
      {!ready && !closed ? <p className="muted" role="status">Importing is available once the collected evidence has loaded.</p> : null}
      <label htmlFor="batch-collect-lines">Verified evidence ids, one per line, optionally followed by a note (up to {EVIDENCE_BATCH_MAX} lines)</label>
      <textarea
        id="batch-collect-lines"
        rows={5}
        value={text}
        spellCheck={false}
        aria-invalid={showErrors}
        aria-describedby={showErrors ? "batch-collect-errors" : undefined}
        onChange={(event) => setText(event.target.value)}
      />
      {showErrors ? (
        <ul id="batch-collect-errors" className="notice-card notice-danger">
          {parsed.errors.map((message) => (
            <li key={message}>{message}</li>
          ))}
        </ul>
      ) : null}
      <button type="submit" disabled={closed || !ready || busy || !valid}>
        {busy ? "Importing..." : "Import evidence"}
      </button>
      {summary ? <p role="status">{summary}</p> : null}
      {notice ? <FailureNotice failure={notice} signInHref={signInHref} /> : null}
    </form>
  );
}
