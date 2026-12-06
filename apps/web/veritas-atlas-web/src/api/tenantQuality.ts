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
  submittedUnassigned: number;
  openDisputes: number;
};

export class MalformedQualityResponse extends Error {
  constructor(detail: string) {
    super(`The quality counts returned an unexpected response (${detail}).`);
    this.name = "MalformedQualityResponse";
  }
}

function count(r: Record<string, unknown>, key: string): number {
  const v = r[key];
  if (typeof v !== "number" || !Number.isSafeInteger(v) || v < 0)
    throw new MalformedQualityResponse(key);
  return v;
}

export function parsePublicationQuality(raw: unknown): PublicationQuality {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw))
    throw new MalformedQualityResponse("object");
  const r = raw as Record<string, unknown>;
  const asOfUtc = r.asOfUtc;
  if (typeof asOfUtc !== "string" || Number.isNaN(Date.parse(asOfUtc)))
    throw new MalformedQualityResponse("asOfUtc");
  const states = r.byState;
  if (typeof states !== "object" || states === null || Array.isArray(states))
    throw new MalformedQualityResponse("byState");
  const s = states as Record<string, unknown>;
  if (Object.keys(s).length !== LIFECYCLE_STATES.length)
    throw new MalformedQualityResponse("byState keys");
  const byState = {} as Record<LifecycleStateName, number>;
  for (const name of LIFECYCLE_STATES) byState[name] = count(s, name);

  const totalRevisions = count(r, "totalRevisions");
  const sum = LIFECYCLE_STATES.reduce((acc, name) => acc + byState[name], 0);
  if (sum !== totalRevisions)
    throw new MalformedQualityResponse("totalRevisions");

  const publishedNeedingAttention = count(r, "publishedNeedingAttention");
  const publishedEvidenceNotCurrent = count(r, "publishedEvidenceNotCurrent");
  const publishedSuperseded = count(r, "publishedSuperseded");
  const publishedExpired = count(r, "publishedExpired");
  const publishedDisclosingContradiction = count(
    r,
    "publishedDisclosingContradiction",
  );
  if (publishedDisclosingContradiction > byState.Published) {
    throw new MalformedQualityResponse(
      "disclosing contradiction exceeds published",
    );
  }
  // Every attention figure is a subset of the Published revisions.
  for (const n of [
    publishedNeedingAttention,
    publishedEvidenceNotCurrent,
    publishedSuperseded,
    publishedExpired,
  ]) {
    if (n > byState.Published)
      throw new MalformedQualityResponse("attention exceeds published");
  }
  if (
    publishedNeedingAttention <
    Math.max(publishedEvidenceNotCurrent, publishedSuperseded, publishedExpired)
  ) {
    throw new MalformedQualityResponse("attention below a component");
  }

  const submittedUnassigned = count(r, "submittedUnassigned");
  const openDisputes = count(r, "openDisputes");
  // Unassigned revisions are a subset of the Submitted ones.
  if (submittedUnassigned > byState.Submitted)
    throw new MalformedQualityResponse("unassigned exceeds submitted");

  return {
    asOfUtc,
    totalRevisions,
    byState,
    publishedNeedingAttention,
    publishedEvidenceNotCurrent,
    publishedSuperseded,
    publishedExpired,
    publishedDisclosingContradiction,
    submittedUnassigned,
    openDisputes,
  };
}

export type QualityFailure = {
  kind: "unauthenticated" | "forbidden" | "offline" | "server" | "malformed";
  message: string;
};

// Fixed messages only: server text is never echoed.
export function classifyQualityFailure(
  error: unknown,
  online: boolean = true,
): QualityFailure {
  if (error instanceof MalformedQualityResponse)
    return { kind: "malformed", message: error.message };
  const status =
    typeof error === "object" && error !== null
      ? (error as { status?: unknown }).status
      : undefined;
  if (status === 401) {
    return {
      kind: "unauthenticated",
      message: "Your session has ended or is not valid. Sign in again.",
    };
  }
  if (status === 403) {
    return {
      kind: "forbidden",
      message: "Your role may not read publication quality counts.",
    };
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

// VER-P1-06 slice 5: read-only client for GET /api/v1/tenant-quality/retrieval (admin only, counts only).

export const TENANT_RETRIEVAL_QUALITY_PATH = "/api/v1/tenant-quality/retrieval";

export const FAILURE_CLASSES = [
  "network",
  "timeout",
  "http_status",
  "size_limit",
  "policy_denied",
] as const;
export type FailureClassName = (typeof FAILURE_CLASSES)[number];

export type RetrievalReliability = {
  asOfUtc: string;
  windowStartUtc: string;
  totalAttempts: number;
  succeeded: number;
  failed: number;
  failedByClass: Record<FailureClassName, number>;
};

export function parseRetrievalReliability(raw: unknown): RetrievalReliability {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw))
    throw new MalformedQualityResponse("object");
  const r = raw as Record<string, unknown>;
  const asOfUtc = r.asOfUtc;
  const windowStartUtc = r.windowStartUtc;
  if (typeof asOfUtc !== "string" || Number.isNaN(Date.parse(asOfUtc)))
    throw new MalformedQualityResponse("asOfUtc");
  if (
    typeof windowStartUtc !== "string" ||
    Number.isNaN(Date.parse(windowStartUtc))
  ) {
    throw new MalformedQualityResponse("windowStartUtc");
  }
  if (Date.parse(windowStartUtc) >= Date.parse(asOfUtc))
    throw new MalformedQualityResponse("window");
  const classes = r.failedByClass;
  if (
    typeof classes !== "object" ||
    classes === null ||
    Array.isArray(classes)
  ) {
    throw new MalformedQualityResponse("failedByClass");
  }
  const c = classes as Record<string, unknown>;
  if (Object.keys(c).length !== FAILURE_CLASSES.length)
    throw new MalformedQualityResponse("failedByClass keys");
  const failedByClass = {} as Record<FailureClassName, number>;
  for (const name of FAILURE_CLASSES) failedByClass[name] = count(c, name);

  const totalAttempts = count(r, "totalAttempts");
  const succeeded = count(r, "succeeded");
  const failed = count(r, "failed");
  if (succeeded + failed !== totalAttempts)
    throw new MalformedQualityResponse("totalAttempts");
  if (
    FAILURE_CLASSES.reduce((acc, name) => acc + failedByClass[name], 0) !==
    failed
  ) {
    throw new MalformedQualityResponse("failed");
  }
  return {
    asOfUtc,
    windowStartUtc,
    totalAttempts,
    succeeded,
    failed,
    failedByClass,
  };
}

export async function getRetrievalReliability(): Promise<RetrievalReliability> {
  return parseRetrievalReliability(
    await apiGet<unknown>(TENANT_RETRIEVAL_QUALITY_PATH),
  );
}

export type RetrievalFailure = {
  kind: "admin_only" | "unauthenticated" | "offline" | "server" | "malformed";
  message: string;
};

// Fixed messages only: server text is never echoed. A 403 is the expected answer for a non-admin role.
export function classifyRetrievalFailure(
  error: unknown,
  online: boolean = true,
): RetrievalFailure {
  if (error instanceof MalformedQualityResponse)
    return { kind: "malformed", message: error.message };
  const status =
    typeof error === "object" && error !== null
      ? (error as { status?: unknown }).status
      : undefined;
  if (status === 403) {
    return {
      kind: "admin_only",
      message:
        "Retrieval reliability counts are visible to organization admins only.",
    };
  }
  if (status === 401) {
    return {
      kind: "unauthenticated",
      message: "Your session has ended or is not valid. Sign in again.",
    };
  }
  if (typeof status === "number") {
    return {
      kind: "server",
      message: `The retrieval reliability counts failed to load (HTTP ${status}). Nothing is shown rather than a guess.`,
    };
  }
  return {
    kind: "offline",
    message: online
      ? "The retrieval reliability counts could not be reached. Check your connection and try again."
      : "You appear to be offline. Reconnect and try again.",
  };
}

// VER-P1-06 slice 6: read-only client for GET /api/v1/tenant-quality/parsing (admin only, counts only).

export const TENANT_PARSE_QUALITY_PATH = "/api/v1/tenant-quality/parsing";

export const PARSE_FAILURE_CLASSES = [
  "unsupported_format",
  "malformed",
  "oversized",
  "parser_error",
] as const;
export type ParseFailureClassName = (typeof PARSE_FAILURE_CLASSES)[number];

export type ParseReliability = {
  asOfUtc: string;
  windowStartUtc: string;
  totalRuns: number;
  parsedUnverified: number;
  failed: number;
  failedByClass: Record<ParseFailureClassName, number>;
};

export function parseParseReliability(raw: unknown): ParseReliability {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw))
    throw new MalformedQualityResponse("object");
  const r = raw as Record<string, unknown>;
  const asOfUtc = r.asOfUtc;
  const windowStartUtc = r.windowStartUtc;
  if (typeof asOfUtc !== "string" || Number.isNaN(Date.parse(asOfUtc)))
    throw new MalformedQualityResponse("asOfUtc");
  if (
    typeof windowStartUtc !== "string" ||
    Number.isNaN(Date.parse(windowStartUtc))
  ) {
    throw new MalformedQualityResponse("windowStartUtc");
  }
  if (Date.parse(windowStartUtc) >= Date.parse(asOfUtc))
    throw new MalformedQualityResponse("window");
  const classes = r.failedByClass;
  if (
    typeof classes !== "object" ||
    classes === null ||
    Array.isArray(classes)
  ) {
    throw new MalformedQualityResponse("failedByClass");
  }
  const c = classes as Record<string, unknown>;
  if (Object.keys(c).length !== PARSE_FAILURE_CLASSES.length)
    throw new MalformedQualityResponse("failedByClass keys");
  const failedByClass = {} as Record<ParseFailureClassName, number>;
  for (const name of PARSE_FAILURE_CLASSES)
    failedByClass[name] = count(c, name);

  const totalRuns = count(r, "totalRuns");
  const parsedUnverified = count(r, "parsedUnverified");
  const failed = count(r, "failed");
  if (parsedUnverified + failed !== totalRuns)
    throw new MalformedQualityResponse("totalRuns");
  if (
    PARSE_FAILURE_CLASSES.reduce(
      (acc, name) => acc + failedByClass[name],
      0,
    ) !== failed
  ) {
    throw new MalformedQualityResponse("failed");
  }
  return {
    asOfUtc,
    windowStartUtc,
    totalRuns,
    parsedUnverified,
    failed,
    failedByClass,
  };
}

export async function getParseReliability(): Promise<ParseReliability> {
  return parseParseReliability(
    await apiGet<unknown>(TENANT_PARSE_QUALITY_PATH),
  );
}

export type ParseFailure = {
  kind: "admin_only" | "unauthenticated" | "offline" | "server" | "malformed";
  message: string;
};

// Fixed messages only: server text is never echoed. A 403 is the expected answer for a non-admin role.
export function classifyParseFailure(
  error: unknown,
  online: boolean = true,
): ParseFailure {
  if (error instanceof MalformedQualityResponse)
    return { kind: "malformed", message: error.message };
  const status =
    typeof error === "object" && error !== null
      ? (error as { status?: unknown }).status
      : undefined;
  if (status === 403) {
    return {
      kind: "admin_only",
      message:
        "Parse reliability counts are visible to organization admins only.",
    };
  }
  if (status === 401) {
    return {
      kind: "unauthenticated",
      message: "Your session has ended or is not valid. Sign in again.",
    };
  }
  if (typeof status === "number") {
    return {
      kind: "server",
      message: `The parse reliability counts failed to load (HTTP ${status}). Nothing is shown rather than a guess.`,
    };
  }
  return {
    kind: "offline",
    message: online
      ? "The parse reliability counts could not be reached. Check your connection and try again."
      : "You appear to be offline. Reconnect and try again.",
  };
}

// VER-P1-06 slice 9: read-only client for GET /api/v1/tenant-quality/coverage (admin only, counts only).

export const TENANT_COVERAGE_QUALITY_PATH = "/api/v1/tenant-quality/coverage";

export type ResearchCoverage = {
  asOfUtc: string;
  totalInvestigations: number;
  investigationsWithEvidence: number;
  investigationsWithoutEvidence: number;
  evidenceItems: number;
};

const COVERAGE_KEYS = [
  "asOfUtc",
  "totalInvestigations",
  "investigationsWithEvidence",
  "investigationsWithoutEvidence",
  "evidenceItems",
];

export function parseResearchCoverage(raw: unknown): ResearchCoverage {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw))
    throw new MalformedQualityResponse("object");
  const r = raw as Record<string, unknown>;
  const keys = Object.keys(r);
  if (
    keys.length !== COVERAGE_KEYS.length ||
    !COVERAGE_KEYS.every((k) => keys.includes(k))
  ) {
    throw new MalformedQualityResponse("fields");
  }
  const asOfUtc = r.asOfUtc;
  if (typeof asOfUtc !== "string" || Number.isNaN(Date.parse(asOfUtc)))
    throw new MalformedQualityResponse("asOfUtc");
  const totalInvestigations = count(r, "totalInvestigations");
  const investigationsWithEvidence = count(r, "investigationsWithEvidence");
  const investigationsWithoutEvidence = count(
    r,
    "investigationsWithoutEvidence",
  );
  const evidenceItems = count(r, "evidenceItems");
  if (
    investigationsWithEvidence + investigationsWithoutEvidence !==
    totalInvestigations
  )
    throw new MalformedQualityResponse("totalInvestigations");
  // Each investigation with evidence holds at least one collected item.
  if (evidenceItems < investigationsWithEvidence)
    throw new MalformedQualityResponse("evidenceItems");
  return {
    asOfUtc,
    totalInvestigations,
    investigationsWithEvidence,
    investigationsWithoutEvidence,
    evidenceItems,
  };
}

export async function getResearchCoverage(): Promise<ResearchCoverage> {
  return parseResearchCoverage(
    await apiGet<unknown>(TENANT_COVERAGE_QUALITY_PATH),
  );
}

export type CoverageFailure = {
  kind: "admin_only" | "unauthenticated" | "offline" | "server" | "malformed";
  message: string;
};

// Fixed messages only: server text is never echoed. A 403 is the expected answer for a non-admin role.
export function classifyCoverageFailure(
  error: unknown,
  online: boolean = true,
): CoverageFailure {
  if (error instanceof MalformedQualityResponse)
    return { kind: "malformed", message: error.message };
  const status =
    typeof error === "object" && error !== null
      ? (error as { status?: unknown }).status
      : undefined;
  if (status === 403) {
    return {
      kind: "admin_only",
      message:
        "Research coverage counts are visible to organization admins only.",
    };
  }
  if (status === 401) {
    return {
      kind: "unauthenticated",
      message: "Your session has ended or is not valid. Sign in again.",
    };
  }
  if (typeof status === "number") {
    return {
      kind: "server",
      message: `The research coverage counts failed to load (HTTP ${status}). Nothing is shown rather than a guess.`,
    };
  }
  return {
    kind: "offline",
    message: online
      ? "The research coverage counts could not be reached. Check your connection and try again."
      : "You appear to be offline. Reconnect and try again.",
  };
}
