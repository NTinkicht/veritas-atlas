import { apiGet } from "./http";

// VER-P1-02 (#444): client for the read-only tracked disputes of a publication revision.
// The server is the authority; this only parses and shows what it returns.

export type RevisionDispute = {
  id: string;
  decisionVersion: number;
  status: "Open" | "Resolved";
  openedBy: string;
  reason: string;
  openedAtUtc: string;
  resolvedBy: string | null;
  resolutionNote: string | null;
  resolvedAtUtc: string | null;
};

export class MalformedDisputeResponse extends Error {
  constructor(detail: string) {
    super(`The dispute service returned an unexpected response (${detail}).`);
    this.name = "MalformedDisputeResponse";
  }
}

const disputesPath = (revisionId: string) => `/api/v1/tenant-publication-revisions/${encodeURIComponent(revisionId)}/disputes`;

function requiredText(r: Record<string, unknown>, key: string): string {
  const value = r[key];
  if (typeof value !== "string" || value.length === 0) throw new MalformedDisputeResponse(`${key} missing`);
  return value;
}

function utc(r: Record<string, unknown>, key: string): string {
  const value = requiredText(r, key);
  if (Number.isNaN(Date.parse(value))) throw new MalformedDisputeResponse(key);
  return value;
}

export function parseDispute(item: unknown): RevisionDispute {
  if (typeof item !== "object" || item === null) throw new MalformedDisputeResponse("not an object");
  const r = item as Record<string, unknown>;
  const decisionVersion = r.decisionVersion;
  if (typeof decisionVersion !== "number" || !Number.isSafeInteger(decisionVersion) || decisionVersion <= 0) {
    throw new MalformedDisputeResponse("decisionVersion");
  }
  const status = r.status;
  if (status !== "Open" && status !== "Resolved") throw new MalformedDisputeResponse("status");
  const base = {
    id: requiredText(r, "id"),
    decisionVersion,
    openedBy: requiredText(r, "openedBy"),
    reason: requiredText(r, "reason"),
    openedAtUtc: utc(r, "openedAtUtc"),
  };
  const resolverFields = [r.resolvedBy, r.resolutionNote, r.resolvedAtUtc];
  if (status === "Open") {
    if (resolverFields.some((v) => v !== null && v !== undefined)) throw new MalformedDisputeResponse("open dispute carries resolution");
    return { ...base, status, resolvedBy: null, resolutionNote: null, resolvedAtUtc: null };
  }
  return { ...base, status, resolvedBy: requiredText(r, "resolvedBy"), resolutionNote: requiredText(r, "resolutionNote"), resolvedAtUtc: utc(r, "resolvedAtUtc") };
}

// Fail closed: one malformed row rejects the whole list. Server order (oldest first) is kept.
export function parseDisputeList(raw: unknown): RevisionDispute[] {
  if (typeof raw !== "object" || raw === null || !Array.isArray((raw as { disputes?: unknown }).disputes)) {
    throw new MalformedDisputeResponse("disputes missing");
  }
  return (raw as { disputes: unknown[] }).disputes.map(parseDispute);
}

export type DisputeFailure = {
  kind: "unauthenticated" | "forbidden" | "not-found" | "server" | "offline" | "malformed";
  message: string;
};

export function classifyDisputeFailure(error: unknown, online: boolean = true): DisputeFailure {
  if (error instanceof MalformedDisputeResponse) return { kind: "malformed", message: error.message };
  const status = typeof error === "object" && error !== null ? (error as { status?: unknown }).status : undefined;
  if (status === 401) return { kind: "unauthenticated", message: "Your session has ended or is not valid. Sign in again." };
  if (status === 403) return { kind: "forbidden", message: "Your role may not read disputes." };
  if (status === 404) return { kind: "not-found", message: "The publication revision was not found." };
  if (typeof status === "number") {
    return { kind: "server", message: `The dispute service failed (HTTP ${status}). Nothing is shown rather than a guess.` };
  }
  return {
    kind: "offline",
    message: online ? "The dispute service could not be reached. Check your connection and try again." : "You appear to be offline. Reconnect and try again.",
  };
}

export async function listDisputes(revisionId: string): Promise<RevisionDispute[]> {
  return parseDisputeList(await apiGet<unknown>(disputesPath(revisionId)));
}
