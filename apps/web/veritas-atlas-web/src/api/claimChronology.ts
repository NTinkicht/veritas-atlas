import { apiPost } from "./http";
import { buildGraphBody, classifyGraphFailure, type ClaimInput, type GraphFailure } from "./claimRelationGraph";

// VER-P1-04 slice 2: client for the stateless claim chronology (POST /api/v1/tenant-claims/chronology).
// Input rules are shared with the relation graph. The response is parsed fail-closed: any unknown flag, a
// claim missing from or added to the request, or evidenceVerified other than false rejects the whole response.
// Evidence references are echoed by the server, never verified. No seeded fallback.

export const CHRONOLOGY_PATH = "/api/v1/tenant-claims/chronology";

export const FLAGS = ["undated", "entity_unresolved", "similar_name_other_entity", "same_event_duplicate", "same_date_disagreement"] as const;
export type ChronologyFlag = (typeof FLAGS)[number];

export type ChronologyEntry = {
  claimId: string;
  evidenceRef: string;
  sourceId: string | null;
  predicate: string;
  negated: boolean;
  value: string | null;
  asOf: string | null;
  flags: ChronologyFlag[];
  duplicateOfClaimId: string | null;
  subject: string;
};
export type EntityChronology = { entityKey: string | null; subjects: string[]; entries: ChronologyEntry[]; undated: ChronologyEntry[] };
export type ClaimChronology = { entities: EntityChronology[]; unlinked: EntityChronology | null };

export class MalformedChronologyResponse extends Error {
  constructor(detail: string) {
    super(`The chronology service returned an unexpected response (${detail}).`);
    this.name = "MalformedChronologyResponse";
  }
}

const bad = (what: string): never => {
  throw new MalformedChronologyResponse(what);
};
const obj = (v: unknown, what: string): Record<string, unknown> =>
  typeof v === "object" && v !== null && !Array.isArray(v) ? (v as Record<string, unknown>) : bad(what);
const arr = (v: unknown, what: string): unknown[] => (Array.isArray(v) ? v : bad(what));
const str = (v: unknown, what: string): string => (typeof v === "string" && v.length > 0 ? v : bad(what));
const optStr = (v: unknown, what: string): string | null => (v === null || v === undefined ? null : str(v, what));

function parseEntry(raw: unknown): ChronologyEntry {
  const o = obj(raw, "entry");
  if (typeof o.negated !== "boolean") bad("entry negated");
  const asOf = optStr(o.asOf, "entry asOf");
  if (asOf !== null && !/^\d{4}-\d{2}-\d{2}$/.test(asOf)) bad("entry asOf");
  const flags = arr(o.flags, "entry flags").map((f) => {
    const hit = FLAGS.find((n) => n === f);
    return hit ?? bad("entry flag");
  });
  return {
    claimId: str(o.claimId, "entry claimId"),
    evidenceRef: str(o.evidenceRef, "entry evidenceRef"),
    sourceId: optStr(o.sourceId, "entry sourceId"),
    predicate: str(o.predicate, "entry predicate"),
    negated: o.negated as boolean,
    value: optStr(o.value, "entry value"),
    asOf,
    flags,
    duplicateOfClaimId: optStr(o.duplicateOfClaimId, "entry duplicateOfClaimId"),
    subject: str(o.subject, "entry subject"),
  };
}

function parseEntity(raw: unknown): EntityChronology {
  const o = obj(raw, "entity");
  const entries = arr(o.entries, "entity entries").map(parseEntry);
  const undated = arr(o.undated, "entity undated").map(parseEntry);
  if (entries.some((e) => e.asOf === null) || undated.some((e) => e.asOf !== null)) bad("entry placement");
  return { entityKey: optStr(o.entityKey, "entity key"), subjects: arr(o.subjects, "entity subjects").map((s) => str(s, "entity subject")), entries, undated };
}

export function parseChronologyResponse(raw: unknown, expectedClaimIds: readonly string[]): ClaimChronology {
  const r = obj(raw, "not an object");
  if (r.evidenceVerified !== false) bad("evidenceVerified");
  const c = obj(r.chronology, "chronology");
  const entities = arr(c.entities, "entities").map(parseEntity);
  const unlinked = c.unlinked === null || c.unlinked === undefined ? null : parseEntity(c.unlinked);
  if (entities.some((e) => e.entityKey === null) || (unlinked !== null && unlinked.entityKey !== null)) bad("entity key placement");
  const all = [...entities, ...(unlinked ? [unlinked] : [])].flatMap((e) => [...e.entries, ...e.undated]);
  const ids = all.map((e) => e.claimId).sort();
  const want = [...expectedClaimIds].sort();
  if (ids.length !== want.length || ids.some((id, i) => id !== want[i])) bad("claim set differs from request");
  const known = new Set(ids);
  if (all.some((e) => e.duplicateOfClaimId !== null && !known.has(e.duplicateOfClaimId))) bad("duplicate references unknown claim");
  return { entities, unlinked };
}

const FLAG_TEXT: Record<ChronologyFlag, string> = {
  undated: "No as-of date, so it is not placed on the timeline.",
  entity_unresolved: "No resolved entity, so it is not linked to any other claim.",
  similar_name_other_entity: "A similar subject name belongs to a different entity. They were not merged.",
  same_event_duplicate: "Another claim states the same thing for the same date. Both are kept.",
  same_date_disagreement: "Claims for the same date disagree, so their order is ambiguous.",
};
export const describeFlag = (flag: ChronologyFlag): string => FLAG_TEXT[flag];

export const classifyChronologyFailure = (error: unknown, online: boolean = true): GraphFailure => {
  if (error instanceof MalformedChronologyResponse) return { kind: "malformed", message: error.message };
  const failure = classifyGraphFailure(error, online);
  const message = failure.message
    .replace("The relation service", "The chronology service")
    .replace("to compare claims", "to build a chronology");
  return { ...failure, message };
};

export async function buildClaimChronology(claims: ClaimInput[]): Promise<ClaimChronology> {
  const body = buildGraphBody(claims);
  const ids = body.claims.map((c) => c.claimId);
  return parseChronologyResponse(await apiPost<unknown, typeof body>(CHRONOLOGY_PATH, body), ids);
}
