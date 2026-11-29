import { apiGet } from "./http";

// VER-P1-02 (#420): client for the read-only tracked editorial decision history of a publication revision.
// The server is the authority; this only parses and shows what it returns.

export type RevisionDecision = {
  version: number;
  action: string;
  fromState: string;
  toState: string;
  actor: string;
  actorRole: string;
  occurredAtUtc: string;
};

export class MalformedDecisionResponse extends Error {
  constructor(detail: string) {
    super(`The decision history service returned an unexpected response (${detail}).`);
    this.name = "MalformedDecisionResponse";
  }
}

const decisionsPath = (revisionId: string) => `/api/v1/tenant-publication-revisions/${encodeURIComponent(revisionId)}/decisions`;

function requiredText(record: Record<string, unknown>, key: string): string {
  const value = record[key];
  if (typeof value !== "string" || value.length === 0) throw new MalformedDecisionResponse(`${key} missing`);
  return value;
}

export function parseDecision(item: unknown): RevisionDecision {
  if (typeof item !== "object" || item === null) throw new MalformedDecisionResponse("not an object");
  const r = item as Record<string, unknown>;
  const version = r.version;
  if (typeof version !== "number" || !Number.isSafeInteger(version) || version < 0) throw new MalformedDecisionResponse("version");
  const occurredAtUtc = requiredText(r, "occurredAtUtc");
  if (Number.isNaN(Date.parse(occurredAtUtc))) throw new MalformedDecisionResponse("occurredAtUtc");
  return {
    version,
    action: requiredText(r, "action"),
    fromState: requiredText(r, "fromState"),
    toState: requiredText(r, "toState"),
    actor: requiredText(r, "actor"),
    actorRole: requiredText(r, "actorRole"),
    occurredAtUtc,
  };
}

// Fail closed: one malformed row rejects the whole history. Server order (oldest first) is kept.
export function parseDecisionList(raw: unknown): RevisionDecision[] {
  if (typeof raw !== "object" || raw === null || !Array.isArray((raw as { decisions?: unknown }).decisions)) {
    throw new MalformedDecisionResponse("decisions missing");
  }
  return (raw as { decisions: unknown[] }).decisions.map(parseDecision);
}

export type DecisionFailure = {
  kind: "unauthenticated" | "forbidden" | "not-found" | "server" | "offline" | "malformed";
  message: string;
};

export function classifyDecisionFailure(error: unknown, online: boolean = true): DecisionFailure {
  if (error instanceof MalformedDecisionResponse) return { kind: "malformed", message: error.message };
  const status = typeof error === "object" && error !== null ? (error as { status?: unknown }).status : undefined;
  if (status === 401) return { kind: "unauthenticated", message: "Your session has ended or is not valid. Sign in again." };
  if (status === 403) return { kind: "forbidden", message: "Your role may not read editorial decisions." };
  if (status === 404) return { kind: "not-found", message: "The publication revision was not found." };
  if (typeof status === "number") {
    return { kind: "server", message: `The decision history service failed (HTTP ${status}). Nothing is shown rather than a guess.` };
  }
  return {
    kind: "offline",
    message: online ? "The decision history service could not be reached. Check your connection and try again." : "You appear to be offline. Reconnect and try again.",
  };
}

export async function listDecisions(revisionId: string): Promise<RevisionDecision[]> {
  return parseDecisionList(await apiGet<unknown>(decisionsPath(revisionId)));
}
