import { apiGet } from "./http";

// VER-P1-06 slice 2: read-only client for GET /api/v1/tenant-quality/publications (counts only).
// A malformed or internally inconsistent response is rejected whole and server text is never echoed.

export const TENANT_QUALITY_PATH = "/api/v1/tenant-quality/publications";

export const LIFECYCLE_STATES = [
  "Draft",
  "Submitted",
  "ChangesRequested",
  "Approved",
  "Published",
  "Withdrawn",
] as const;
export type LifecycleStateName = (typeof LIFECYCLE_STATES)[number];

export type PublicationQuality = {
  asOfUtc: string;
  totalRevisions: number;
  byState: Record<LifecycleStateName, number>;
  publishedNeedingAttention: number;
  publishedEvidenceNotCurrent: number;
  publishedSuperseded: number;
  publishedExpired: number;
  publishedDisclosingContradiction: number;
};

export class MalformedQualityResponse extends Error {
  constructor(detail: string) {
    super(`The quality counts returned an unexpected response (${detail}).`);
    this.name = "MalformedQualityResponse";
  }
}

function count(r: Record<string, unknown>, key: string): number {
  const v = r[key];
  if (typeof v !== "number" || !Number.isSafeInteger(v) || v < 0) throw new MalformedQualityResponse(key);
  return v;
}

export function parsePublicationQuality(raw: unknown): PublicationQuality {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw)) throw new MalformedQualityResponse("object");
  const r = raw as Record<string, unknown>;
  const asOfUtc = r.asOfUtc;
  if (typeof asOfUtc !== "string" || Number.isNaN(Date.parse(asOfUtc))) throw new MalformedQualityResponse("asOfUtc");
  const states = r.byState;
  if (typeof states !== "object" || states === null || Array.isArray(states)) throw new MalformedQualityResponse("byState");
  const s = states as Record<string, unknown>;
  if (Object.keys(s).length !== LIFECYCLE_STATES.length) throw new MalformedQualityResponse("byState keys");
  const byState = {} as Record<LifecycleStateName, number>;
  for (const name of LIFECYCLE_STATES) byState[name] = count(s, name);

  const totalRevisions = count(r, "totalRevisions");
  const sum = LIFECYCLE_STATES.reduce((acc, name) => acc + byState[name], 0);
  if (sum !== totalRevisions) throw new MalformedQualityResponse("totalRevisions");

  const publishedNeedingAttention = count(r, "publishedNeedingAttention");
  const publishedEvidenceNotCurrent = count(r, "publishedEvidenceNotCurrent");
  const publishedSuperseded = count(r, "publishedSuperseded");
  const publishedExpired = count(r, "publishedExpired");
  const publishedDisclosingContradiction = count(r, "publishedDisclosingContradiction");
  if (publishedDisclosingContradiction > byState.Published) {
    throw new MalformedQualityResponse("disclosing contradiction exceeds published");
  }
  // Every attention figure is a subset of the Published revisions.
  for (const n of [publishedNeedingAttention, publishedEvidenceNotCurrent, publishedSuperseded, publishedExpired]) {
    if (n > byState.Published) throw new MalformedQualityResponse("attention exceeds published");
  }
  if (publishedNeedingAttention < Math.max(publishedEvidenceNotCurrent, publishedSuperseded, publishedExpired)) {
    throw new MalformedQualityResponse("attention below a component");
  }

  return {
    asOfUtc,
    totalRevisions,
    byState,
    publishedNeedingAttention,
    publishedEvidenceNotCurrent,
    publishedSuperseded,
    publishedExpired,
    publishedDisclosingContradiction,
  };
}

export type QualityFailure = {
  kind: "unauthenticated" | "forbidden" | "offline" | "server" | "malformed";
  message: string;
};

// Fixed messages only: server text is never echoed.
export function classifyQualityFailure(error: unknown, online: boolean = true): QualityFailure {
  if (error instanceof MalformedQualityResponse) return { kind: "malformed", message: error.message };
  const status =
    typeof error === "object" && error !== null ? (error as { status?: unknown }).status : undefined;
  if (status === 401) {
    return { kind: "unauthenticated", message: "Your session has ended or is not valid. Sign in again." };
  }
  if (status === 403) {
    return { kind: "forbidden", message: "Your role may not read publication quality counts." };
  }
  if (typeof status === "number") {
    return {
      kind: "server",
      message: `The quality counts failed to load (HTTP ${status}). Nothing is shown rather than a guess.`,
    };
  }
  return {
    kind: "offline",
    message: online
      ? "The quality counts could not be reached. Check your connection and try again."
      : "You appear to be offline. Reconnect and try again.",
  };
}

export async function getPublicationQuality(): Promise<PublicationQuality> {
  return parsePublicationQuality(await apiGet<unknown>(TENANT_QUALITY_PATH));
}
