import { apiDelete, apiGet, apiPost, apiPut } from "./http";

// VER-P0-17: read-only client for the tenant-scoped investigation workspace API
// (VER-P0-10, /api/v1/tenant-investigations). No seeded or cached fallback: what is shown is
// exactly what the API returned, and a malformed response is rejected whole (fail closed).

export type InvestigationState = "open" | "closed";

export type Investigation = {
  id: string;
  title: string;
  createdBySubject: string;
  createdAtUtc: string;
  state: InvestigationState;
  /** Optimistic-concurrency version last read; sent back as expectedVersion on close/reopen. */
  version: number;
};

export type CollectedEvidenceItem = {
  id: string;
  evidenceVerificationId: string;
  note: string | null;
  collectedBySubject: string;
  createdAtUtc: string;
};

export const INVESTIGATIONS_PATH = "/api/v1/tenant-investigations";
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export class MalformedInvestigationResponse extends Error {
  constructor(detail: string) {
    super(`The investigation service returned an unexpected response (${detail}).`);
    this.name = "MalformedInvestigationResponse";
  }
}

export function evidenceItemsPath(investigationId: string): string {
  if (!GUID.test(investigationId)) throw new MalformedInvestigationResponse("investigation id is not a GUID");
  return `${INVESTIGATIONS_PATH}/${investigationId}/evidence-items`;
}

function items(raw: unknown): Record<string, unknown>[] {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("not an object");
  const list = (raw as Record<string, unknown>).items;
  if (!Array.isArray(list)) throw new MalformedInvestigationResponse("items missing");
  return list.map((item, index) => {
    if (typeof item !== "object" || item === null) throw new MalformedInvestigationResponse(`item ${index}`);
    return item as Record<string, unknown>;
  });
}

function text(record: Record<string, unknown>, key: string, index: number, label: string = "item"): string {
  const value = record[key];
  if (typeof value !== "string" || value.length === 0) throw new MalformedInvestigationResponse(`${label} ${index} ${key}`);
  return value;
}

function guid(record: Record<string, unknown>, key: string, index: number, label: string = "item"): string {
  const value = text(record, key, index, label);
  if (!GUID.test(value)) throw new MalformedInvestigationResponse(`${label} ${index} ${key}`);
  return value;
}

function toInvestigation(r: Record<string, unknown>, i: number): Investigation {
  const state = r.state;
  if (state !== "open" && state !== "closed") throw new MalformedInvestigationResponse(`item ${i} state`);
  const version = r.version;
  if (typeof version !== "number" || !Number.isInteger(version) || version < 0) {
    throw new MalformedInvestigationResponse(`item ${i} version`);
  }
  return {
    id: guid(r, "id", i),
    title: text(r, "title", i),
    createdBySubject: text(r, "createdBySubject", i),
    createdAtUtc: text(r, "createdAtUtc", i),
    state,
    version,
  };
}

/** Mirrors TenantInvestigationEvidenceLimits.MaxBatchSize on the server. */
export const EVIDENCE_BATCH_MAX = 50;

export type BatchEntry = { evidenceVerificationId: string; note: string };
export type BatchLineResult = { entries: BatchEntry[]; errors: string[] };

/**
 * VER-P1-01: parses "<verification id>[ <note>]" lines (blank lines ignored) with the same rules the server
 * enforces: 1-50 entries, each id a non-nil GUID and unique within the batch, note per the single-collect rule.
 * Any error means nothing may be sent; messages carry the 1-based line number.
 */
export function parseBatchLines(text: string): BatchLineResult {
  const entries: BatchEntry[] = [];
  const errors: string[] = [];
  const seen = new Set<string>();
  let lines = 0;
  text.split(/\r?\n/).forEach((line, index) => {
    if (line.trim().length === 0) return;
    lines += 1;
    const match = /^\s*(\S+)(?:\s+([\s\S]*))?$/.exec(line);
    const id = match?.[1] ?? "";
    const note = (match?.[2] ?? "").trim();
    const n = index + 1;
    if (!isValidVerificationId(id)) errors.push(`Line ${n}: the verified evidence id is not valid.`);
    else if (seen.has(id.toLowerCase())) errors.push(`Line ${n}: this evidence id already appears earlier in the batch.`);
    else if (!isValidEvidenceNote(note)) errors.push(`Line ${n}: the note must be 1-${EVIDENCE_NOTE_MAX_LENGTH} characters without control characters.`);
    else {
      seen.add(id.toLowerCase());
      entries.push({ evidenceVerificationId: id, note });
    }
  });
  if (lines === 0) errors.push("Enter at least one verified evidence id.");
  if (lines > EVIDENCE_BATCH_MAX) errors.push(`A batch holds at most ${EVIDENCE_BATCH_MAX} entries.`);
  return { entries, errors };
}

export type BatchCollectResult = { items: CollectedEvidenceItem[]; replayed: number };

/**
 * Imports verified evidence in one all-or-nothing, idempotent request. The response must hold exactly one item
 * per requested id and nothing else, in this investigation; any deviation rejects the whole answer so the board
 * never shows an item that was not asked for.
 */
export async function collectEvidenceBatch(investigationId: string, entries: BatchEntry[]): Promise<BatchCollectResult> {
  if (entries.length < 1 || entries.length > EVIDENCE_BATCH_MAX) throw new MalformedInvestigationResponse("batch size is not valid");
  const ids = new Set(entries.map((e) => e.evidenceVerificationId.toLowerCase()));
  if (ids.size !== entries.length || entries.some((e) => !isValidVerificationId(e.evidenceVerificationId) || !isValidEvidenceNote(e.note))) {
    throw new MalformedInvestigationResponse("batch entries are not valid");
  }
  const raw = await apiPost<unknown, { items: { evidenceVerificationId: string; note?: string }[] }>(
    `${evidenceItemsPath(investigationId)}/batch`,
    { items: entries.map((e) => (e.note.length > 0 ? { evidenceVerificationId: e.evidenceVerificationId, note: e.note } : { evidenceVerificationId: e.evidenceVerificationId })) },
  );
  const rows = typeof raw === "object" && raw !== null ? (raw as { items?: unknown }).items : undefined;
  if (!Array.isArray(rows) || rows.length !== entries.length) throw new MalformedInvestigationResponse("batch answer size does not match");
  const items: CollectedEvidenceItem[] = [];
  let replayed = 0;
  const returned = new Set<string>();
  rows.forEach((row, i) => {
    const entry = typeof row === "object" && row !== null ? (row as { item?: unknown; replayed?: unknown }) : null;
    if (!entry || typeof entry.item !== "object" || entry.item === null || typeof entry.replayed !== "boolean") {
      throw new MalformedInvestigationResponse(`batch entry ${i} is malformed`);
    }
    const record = entry.item as Record<string, unknown>;
    const [item] = parseEvidenceItems({ items: [record] });
    const key = item.evidenceVerificationId.toLowerCase();
    if (guid(record, "investigationId", i).toLowerCase() !== investigationId.toLowerCase() || !ids.has(key) || returned.has(key)) {
      throw new MalformedInvestigationResponse("batch answer does not match the request");
    }
    returned.add(key);
    if (entry.replayed) replayed += 1;
    items.push(item);
  });
  return { items, replayed };
}

export function parseInvestigations(raw: unknown): Investigation[] {
  return items(raw).map(toInvestigation);
}

export function parseEvidenceItems(raw: unknown): CollectedEvidenceItem[] {
  return items(raw).map((r, i) => {
    const note = r.note;
    if (note !== null && note !== undefined && typeof note !== "string") {
      throw new MalformedInvestigationResponse(`item ${i} note`);
    }
    return {
      id: guid(r, "id", i),
      evidenceVerificationId: guid(r, "evidenceVerificationId", i),
      note: typeof note === "string" && note.length > 0 ? note : null,
      collectedBySubject: text(r, "collectedBySubject", i),
      createdAtUtc: text(r, "createdAtUtc", i),
    };
  });
}

export type InvestigationFailureKind = "unauthenticated" | "forbidden" | "not-found" | "conflict" | "offline" | "server" | "malformed";
export type InvestigationFailure = { kind: InvestigationFailureKind; message: string };

export function classifyInvestigationFailure(error: unknown, online: boolean = true): InvestigationFailure {
  if (error instanceof MalformedInvestigationResponse) return { kind: "malformed", message: error.message };
  const status = typeof error === "object" && error !== null ? (error as { status?: unknown }).status : undefined;
  if (status === 401) return { kind: "unauthenticated", message: "Your session has ended or is not valid. Sign in again." };
  if (status === 403) return { kind: "forbidden", message: "Your account is not permitted to do that in this organization's investigations." };
  if (status === 409) return { kind: "conflict", message: "The investigation changed or is already in that state. Reload the list and try again." };
  if (status === 404) return { kind: "not-found", message: "That investigation was not found or is not shared with you." };
  if (typeof status === "number") {
    return { kind: "server", message: `The investigation service failed (HTTP ${status}). Nothing is shown rather than a guess.` };
  }
  return {
    kind: "offline",
    message: online ? "The investigation service could not be reached. Check your connection and try again." : "You appear to be offline. Reconnect and try again.",
  };
}

export async function listInvestigations(): Promise<Investigation[]> {
  return parseInvestigations(await apiGet<unknown>(INVESTIGATIONS_PATH));
}

export async function listEvidenceItems(investigationId: string): Promise<CollectedEvidenceItem[]> {
  return parseEvidenceItems(await apiGet<unknown>(evidenceItemsPath(investigationId)));
}

export type ComparedEvidence = {
  itemId: string;
  evidenceVerificationId: string;
  note: string | null;
  parentEvidenceRef: string;
  rawRetrievalId: string;
  attestationId: string;
  parseRunId: string;
  verifiedAtUtc: string;
};

export type EvidenceComparison = {
  left: ComparedEvidence;
  right: ComparedEvidence;
  sameEvidenceRef: boolean;
  sameRawRetrieval: boolean;
  sameAttestation: boolean;
  sameParseRun: boolean;
};

export function comparisonPath(investigationId: string, leftItemId: string, rightItemId: string): string {
  if (!GUID.test(leftItemId) || !GUID.test(rightItemId)) throw new MalformedInvestigationResponse("item id is not a GUID");
  if (leftItemId.toLowerCase() === rightItemId.toLowerCase()) throw new MalformedInvestigationResponse("items must differ");
  return `${evidenceItemsPath(investigationId)}/comparison?left=${leftItemId}&right=${rightItemId}`;
}

function side(raw: unknown, name: string): ComparedEvidence {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse(`${name} missing`);
  const r = raw as Record<string, unknown>;
  const note = r.note;
  if (note !== null && note !== undefined && typeof note !== "string") throw new MalformedInvestigationResponse(`${name} note`);
  const at = `${name}`;
  return {
    itemId: guid(r, "itemId", 0, at),
    evidenceVerificationId: guid(r, "evidenceVerificationId", 0, at),
    note: typeof note === "string" && note.length > 0 ? note : null,
    parentEvidenceRef: text(r, "parentEvidenceRef", 0, at),
    rawRetrievalId: guid(r, "rawRetrievalId", 0, at),
    attestationId: guid(r, "attestationId", 0, at),
    parseRunId: guid(r, "parseRunId", 0, at),
    verifiedAtUtc: text(r, "verifiedAtUtc", 0, at),
  };
}

function flag(record: Record<string, unknown>, key: string): boolean {
  const value = record[key];
  if (typeof value !== "boolean") throw new MalformedInvestigationResponse(key);
  return value;
}

export function parseEvidenceComparison(raw: unknown): EvidenceComparison {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("not an object");
  const r = raw as Record<string, unknown>;
  const left = side(r.left, "left");
  const right = side(r.right, "right");
  const comparison = {
    left,
    right,
    sameEvidenceRef: flag(r, "sameEvidenceRef"),
    sameRawRetrieval: flag(r, "sameRawRetrieval"),
    sameAttestation: flag(r, "sameAttestation"),
    sameParseRun: flag(r, "sameParseRun"),
  };
  // Fail closed on a response whose flags contradict its own sides.
  if (
    comparison.sameEvidenceRef !== (left.parentEvidenceRef === right.parentEvidenceRef) ||
    comparison.sameRawRetrieval !== (left.rawRetrievalId === right.rawRetrievalId) ||
    comparison.sameAttestation !== (left.attestationId === right.attestationId) ||
    comparison.sameParseRun !== (left.parseRunId === right.parseRunId)
  ) {
    throw new MalformedInvestigationResponse("comparison flags contradict the compared items");
  }
  return comparison;
}

export async function compareEvidenceItems(
  investigationId: string,
  leftItemId: string,
  rightItemId: string,
): Promise<EvidenceComparison> {
  return parseEvidenceComparison(await apiGet<unknown>(comparisonPath(investigationId, leftItemId, rightItemId)));
}

export type EvidenceBookmark = { investigationId: string; evidenceItemId: string; createdAtUtc: string };

export function bookmarksPath(investigationId: string): string {
  if (!GUID.test(investigationId)) throw new MalformedInvestigationResponse("investigation id is not a GUID");
  return `${INVESTIGATIONS_PATH}/${investigationId}/bookmarks`;
}

export function bookmarkPath(investigationId: string, itemId: string): string {
  if (!GUID.test(itemId)) throw new MalformedInvestigationResponse("item id is not a GUID");
  return `${evidenceItemsPath(investigationId)}/${itemId}/bookmark`;
}

function toBookmark(r: Record<string, unknown>, index: number): EvidenceBookmark {
  return {
    investigationId: guid(r, "investigationId", index, "bookmark"),
    evidenceItemId: guid(r, "evidenceItemId", index, "bookmark"),
    createdAtUtc: text(r, "createdAtUtc", index, "bookmark"),
  };
}

export function parseBookmarks(raw: unknown): EvidenceBookmark[] {
  return items(raw).map(toBookmark);
}

export function parseBookmark(raw: unknown): EvidenceBookmark {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("bookmark is not an object");
  return toBookmark(raw as Record<string, unknown>, 0);
}

export async function listBookmarks(investigationId: string): Promise<EvidenceBookmark[]> {
  return parseBookmarks(await apiGet<unknown>(bookmarksPath(investigationId)));
}

/** Idempotent on the server: bookmarking an already bookmarked item replays the original row. */
export async function putBookmark(investigationId: string, itemId: string): Promise<EvidenceBookmark> {
  const bookmark = parseBookmark(await apiPut<unknown>(bookmarkPath(investigationId, itemId)));
  // Fail closed on an answer about some other item or investigation.
  if (
    bookmark.evidenceItemId.toLowerCase() !== itemId.toLowerCase() ||
    bookmark.investigationId.toLowerCase() !== investigationId.toLowerCase()
  ) {
    throw new MalformedInvestigationResponse("bookmark does not match the requested item");
  }
  return bookmark;
}

export async function removeBookmark(investigationId: string, itemId: string): Promise<void> {
  await apiDelete(bookmarkPath(investigationId, itemId));
}

export type EvidenceAnnotation = {
  id: string;
  investigationId: string;
  evidenceItemId: string;
  text: string;
  authorSubject: string;
  createdAtUtc: string;
};

/** Mirrors TenantInvestigationAnnotationLimits on the server. */
export const ANNOTATION_MAX_TEXT_LENGTH = 1000;

/** Client-side mirror of the server text rule so invalid text never reaches the network. */
export function isValidAnnotationText(value: string): boolean {
  if (value.length === 0 || value.length > ANNOTATION_MAX_TEXT_LENGTH) return false;
  if (value.trim().length === 0 || value !== value.trim()) return false;
  // eslint-disable-next-line no-control-regex
  return !/[\u0000-\u0009\u000b-\u001f\u007f-\u009f]/.test(value);
}

export function annotationsPath(investigationId: string, itemId: string): string {
  if (!GUID.test(itemId)) throw new MalformedInvestigationResponse("item id is not a GUID");
  return `${evidenceItemsPath(investigationId)}/${itemId}/annotations`;
}

function toAnnotation(r: Record<string, unknown>, index: number): EvidenceAnnotation {
  return {
    id: guid(r, "id", index, "annotation"),
    investigationId: guid(r, "investigationId", index, "annotation"),
    evidenceItemId: guid(r, "evidenceItemId", index, "annotation"),
    text: text(r, "text", index, "annotation"),
    authorSubject: text(r, "authorSubject", index, "annotation"),
    createdAtUtc: text(r, "createdAtUtc", index, "annotation"),
  };
}

export function parseAnnotations(raw: unknown): EvidenceAnnotation[] {
  return items(raw).map(toAnnotation);
}

export function parseAnnotation(raw: unknown): EvidenceAnnotation {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("annotation is not an object");
  return toAnnotation(raw as Record<string, unknown>, 0);
}

function sameIds(a: EvidenceAnnotation, investigationId: string, itemId: string): boolean {
  return (
    a.investigationId.toLowerCase() === investigationId.toLowerCase() &&
    a.evidenceItemId.toLowerCase() === itemId.toLowerCase()
  );
}

export async function listAnnotations(investigationId: string, itemId: string): Promise<EvidenceAnnotation[]> {
  const list = parseAnnotations(await apiGet<unknown>(annotationsPath(investigationId, itemId)));
  // Fail closed on a list that mentions some other item or investigation.
  if (!list.every((a) => sameIds(a, investigationId, itemId))) {
    throw new MalformedInvestigationResponse("annotation does not match the requested item");
  }
  return list;
}

/** Append-only: the server never edits or deletes. Invalid text is refused before any request. */
export async function addAnnotation(investigationId: string, itemId: string, value: string): Promise<EvidenceAnnotation> {
  const path = annotationsPath(investigationId, itemId);
  if (!isValidAnnotationText(value)) throw new MalformedInvestigationResponse("annotation text is not valid");
  const annotation = parseAnnotation(await apiPost<unknown, { text: string }>(path, { text: value }));
  if (!sameIds(annotation, investigationId, itemId) || annotation.text !== value) {
    throw new MalformedInvestigationResponse("annotation does not match the request");
  }
  return annotation;
}

/** After a save succeeded: clear the draft only if the analyst did not keep typing while it was pending. */
export function draftAfterSave(currentDraft: string, submitted: string): string {
  return currentDraft === submitted ? "" : currentDraft;
}

/** Mirrors TenantInvestigationLimits on the server. */
export const INVESTIGATION_MAX_TITLE_LENGTH = 200;

/** Client-side mirror of the server title rule so an invalid title never reaches the network. */
export function isValidInvestigationTitle(value: string): boolean {
  if (value.length === 0 || value.length > INVESTIGATION_MAX_TITLE_LENGTH) return false;
  if (value.trim().length === 0 || value !== value.trim()) return false;
  // eslint-disable-next-line no-control-regex
  return !/[\u0000-\u001f\u007f-\u009f]/.test(value);
}

/**
 * Opens an investigation. The server is idempotent on creationKey: resending the same key and title
 * replays the stored row, so a retry after a lost answer never creates a second investigation.
 */
export async function createInvestigation(title: string, creationKey: string): Promise<Investigation> {
  if (!isValidInvestigationTitle(title)) throw new MalformedInvestigationResponse("investigation title is not valid");
  if (creationKey.length === 0 || creationKey.length > 200) throw new MalformedInvestigationResponse("creation key is not valid");
  const raw = await apiPost<unknown, { creationKey: string; title: string }>(INVESTIGATIONS_PATH, { creationKey, title });
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("investigation is not an object");
  const created = toInvestigation(raw as Record<string, unknown>, 0);
  // Fail closed on an answer about some other investigation.
  if (created.title !== title) throw new MalformedInvestigationResponse("investigation does not match the request");
  return created;
}

/** Created rows first, then the server list without duplicates of them. */
export function mergeCreated(created: Investigation[], listed: Investigation[]): Investigation[] {
  const ids = new Set(created.map((i) => i.id));
  return [...created, ...listed.filter((i) => !ids.has(i.id))];
}

/**
 * Closes or reopens an investigation. Never optimistic: the caller shows the new state only from the
 * returned row, which must be about the same investigation, be in the requested state and carry a
 * version that did not go backwards; anything else is rejected whole.
 */
export async function transitionInvestigation(investigation: Investigation, close: boolean): Promise<Investigation> {
  if (!GUID.test(investigation.id)) throw new MalformedInvestigationResponse("investigation id is not a GUID");
  const raw = await apiPost<unknown, { expectedVersion: number }>(
    `${INVESTIGATIONS_PATH}/${investigation.id}/${close ? "close" : "reopen"}`,
    { expectedVersion: investigation.version },
  );
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("investigation is not an object");
  const updated = toInvestigation(raw as Record<string, unknown>, 0);
  if (
    updated.id.toLowerCase() !== investigation.id.toLowerCase() ||
    updated.state !== (close ? "closed" : "open") ||
    updated.version < investigation.version
  ) {
    throw new MalformedInvestigationResponse("investigation does not match the request");
  }
  return updated;
}

export type InvestigationShare = { investigationId: string; granteeSubject: string; grantedBySubject: string; grantedAtUtc: string };

/** Mirrors TenantInvestigationShareLimits.MaxGranteeLength on the server. */
export const SHARE_MAX_GRANTEE_LENGTH = 163;

/** Client-side mirror of the server grantee rule so an invalid subject never reaches the network. */
export function isValidGrantee(value: string): boolean {
  if (value.length === 0 || value.length > SHARE_MAX_GRANTEE_LENGTH) return false;
  if (value.trim().length === 0 || value !== value.trim()) return false;
  // eslint-disable-next-line no-control-regex
  return !/[\u0000-\u001f\u007f-\u009f]/.test(value);
}

export function sharesPath(investigationId: string): string {
  if (!GUID.test(investigationId)) throw new MalformedInvestigationResponse("investigation id is not a GUID");
  return `${INVESTIGATIONS_PATH}/${investigationId}/shares`;
}

export function sharePath(investigationId: string, grantee: string): string {
  if (!isValidGrantee(grantee)) throw new MalformedInvestigationResponse("grantee is not valid");
  return `${sharesPath(investigationId)}/${encodeURIComponent(grantee)}`;
}

function toShare(r: Record<string, unknown>, index: number): InvestigationShare {
  return {
    investigationId: guid(r, "investigationId", index, "share"),
    granteeSubject: text(r, "granteeSubject", index, "share"),
    grantedBySubject: text(r, "grantedBySubject", index, "share"),
    grantedAtUtc: text(r, "grantedAtUtc", index, "share"),
  };
}

export function parseShares(raw: unknown): InvestigationShare[] {
  return items(raw).map(toShare);
}

export function parseShare(raw: unknown): InvestigationShare {
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("share is not an object");
  return toShare(raw as Record<string, unknown>, 0);
}

export async function listShares(investigationId: string): Promise<InvestigationShare[]> {
  const list = parseShares(await apiGet<unknown>(sharesPath(investigationId)));
  // Fail closed on a list that mentions some other investigation.
  if (!list.every((s) => s.investigationId.toLowerCase() === investigationId.toLowerCase())) {
    throw new MalformedInvestigationResponse("share does not match the requested investigation");
  }
  return list;
}

/** Idempotent on the server: granting an active share replays the stored row. */
export async function grantShare(investigationId: string, grantee: string): Promise<InvestigationShare> {
  const path = sharePath(investigationId, grantee);
  const share = parseShare(await apiPut<unknown>(path));
  if (share.investigationId.toLowerCase() !== investigationId.toLowerCase() || share.granteeSubject !== grantee) {
    throw new MalformedInvestigationResponse("share does not match the request");
  }
  return share;
}

export async function revokeShare(investigationId: string, grantee: string): Promise<void> {
  await apiDelete(sharePath(investigationId, grantee));
}

/** Mirrors TenantInvestigationEvidenceLimits.MaxNoteLength on the server. */
export const EVIDENCE_NOTE_MAX_LENGTH = 500;

/** Client-side mirror of the server verification-id rule: a GUID that is not all zeros. */
export function isValidVerificationId(value: string): boolean {
  return GUID.test(value) && !/^[0-]+$/.test(value.replace(/-/g, ""));
}

/** An omitted note is valid; a present one follows the server rule (1-500 chars, no edge whitespace or control characters). */
export function isValidEvidenceNote(value: string): boolean {
  if (value.length === 0) return true;
  if (value.length > EVIDENCE_NOTE_MAX_LENGTH || value.trim().length === 0 || value !== value.trim()) return false;
  // eslint-disable-next-line no-control-regex
  return !/[\u0000-\u001f\u007f-\u009f]/.test(value);
}

/**
 * Collects one verified evidence record into an investigation. The server decides everything
 * (author role, share authorization, closed investigation, unknown or foreign verification id) and
 * is idempotent per verification id. The returned item must be about the requested verification id;
 * anything else is rejected whole so the board never shows an item that was not asked for.
 */
export async function collectEvidence(
  investigationId: string,
  evidenceVerificationId: string,
  note: string,
): Promise<CollectedEvidenceItem> {
  if (!isValidVerificationId(evidenceVerificationId)) throw new MalformedInvestigationResponse("verification id is not valid");
  if (!isValidEvidenceNote(note)) throw new MalformedInvestigationResponse("note is not valid");
  const raw = await apiPost<unknown, { evidenceVerificationId: string; note?: string }>(
    evidenceItemsPath(investigationId),
    note.length > 0 ? { evidenceVerificationId, note } : { evidenceVerificationId },
  );
  if (typeof raw !== "object" || raw === null) throw new MalformedInvestigationResponse("item is not an object");
  const record = raw as Record<string, unknown>;
  const [item] = parseEvidenceItems({ items: [record] });
  if (
    guid(record, "investigationId", 0).toLowerCase() !== investigationId.toLowerCase() ||
    item.evidenceVerificationId.toLowerCase() !== evidenceVerificationId.toLowerCase()
  ) {
    throw new MalformedInvestigationResponse("item does not match the request");
  }
  return item;
}
