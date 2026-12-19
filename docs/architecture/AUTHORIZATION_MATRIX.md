# Authorization matrix (VER-P0-01)

Status: characterization of the **current** behavior, pinned by
`tests/VeritasAtlas.Api.Tests/AuthorizationMatrixTests.cs`. It does not grant
or change any permission. Changing a role set or adding an endpoint fails that
test until the pinned matrix and this document are updated together.

## Roles and trust model

- Roles in tokens: `operator`, `analyst`, `reviewer`, `publisher`, `admin`.
  Any other role value is unknown and must not be trusted: a principal with no
  role claim, or with any role claim outside this set (even next to a known one),
  is refused with 403 at the authorization gate (default and fallback policy,
  `KnownRoles`, #264) before any controller runs.
- Authentication: deny by default (fallback policy requires an authenticated
  principal; VER-P0-02, `DefaultAuthenticatedEndpointTests`). The anonymous
  surface is exactly: `/health`, `/health/live`, `/health/ready`,
  `GET auth-diagnostics/public`, `POST auth/login`, and the anonymous
  public-reader route `GET public/publications/{id}`.
- Role checks are imperative inside controllers (`HasExactlyOneRoleIn`), not
  declarative attributes, so they are verified by calling the real endpoints.
- Tenant scope (owner decision A, #80): the tenant is a signed `tenant` claim.
  `tenant-*` endpoints filter by the caller's tenant; a cross-tenant id answers
  404. Legacy non-tenant endpoints (`cases`, `claims`, `sources`, ...) predate
  the tenant model and stay unscoped until VER-P0-18.

## Product workflow and who may act

query -> evidence -> claims -> review -> publication:

- Quality counts (`GET tenant-quality/publications`, VER-P1-06 slice 1): every lifecycle role may read tenant-scoped revision counts by state and the number of Published revisions whose evidence is not Current, superseded or expired; the response carries counts only, never ids or text, and never another tenant's rows.
- Retrieval reliability (`GET tenant-quality/retrieval`, VER-P1-06 slice 3): admin only, like the fetch-attempt list; trailing 30-day counts of fetch attempts (succeeded, failed, failed by class), counts only, never URIs, source ids or another tenant's rows.
- Parse reliability (`GET tenant-quality/parsing`, VER-P1-06 slice 5): admin only, like retrieval reliability; trailing 30-day counts of parse runs (parsed unverified, failed, failed by class), counts only, never run keys, retrieval ids or another tenant's rows.
- Research coverage (`GET tenant-quality/coverage`, VER-P1-06 slice 8): admin only, like retrieval reliability; counts of the tenant's investigations with and without collected evidence and of collected evidence items, counts only, never investigation ids, titles, subjects or notes; the tenant comes only from the token.
- Unsupported-claim rate (`GET tenant-quality/unsupported-claims`, VER-P1-06 slice 9): admin only, like research coverage; computed on demand over the tenant's 500 most recent claims (extraction candidates of its verified evidence) with the claim-to-evidence validator, reporting `unsupported`, `evaluated` and `window` counts only, never claim text, evidence references or another tenant's rows.
- Publication comments (add, list): every lifecycle role (operator, analyst, reviewer, publisher) may add and read, matching who can already read the revision; the history is append-only and tenant-internal (never served to the public reader), a retried add with the same client key is idempotent, and comments never change what any role may do in the lifecycle.
- Publication decision disputes (open, list, resolve): every lifecycle role may open and read a dispute of a decision of a revision it can read; only a reviewer or publisher may resolve, never the subject who opened it, and a dispute resolves exactly once; disputes are append-only apart from that one resolution, tenant-internal (never served to the public reader), and never change what any role may do in the lifecycle.
- Publication reviewer assignment (assign, clear, get): only a publisher may write, every lifecycle role may read; the revision author cannot be assigned, a decided revision (Approved, Published, Withdrawn) refuses changes, and the assignment never changes what any role may do in the lifecycle.
- Investigation folder (set, clear, get): operator and analyst may write, every known workflow role may read; one private folder per subject, and an investigation the caller cannot see answers 404.
- Investigation tags (add, remove, list): operator and analyst may write, every known workflow role may read; each subject sees only its own tags, and an investigation the caller cannot see answers 404.
- Saved evidence searches (create, list, delete): operator and analyst only; each subject sees only its own.
- Investigations, collected evidence, annotations, bookmarks: writes are
  not denied to `operator` and `analyst`; reviewers, publishers and admins are denied.
- Publication revisions: creation is not denied to `operator`/`analyst`; transitions are denied to
  `admin`; visibility changes are denied to everyone except `publisher`; anonymous readers see only explicitly PUBLISHED,
  public-scope revisions.
- Tenant source registry writes (create, fetch policy): denied to every role except `admin`.
- Legacy destructive `POST persistence/reset` and `POST workflow-audit/clear`: denied to every role except `admin`.
- Raw-retrieval retention (`PUT`/`GET .../retention`, `GET .../retention-eligibility`, `POST .../purge`): admin-only; every other role and `intruder` is answered with 403, so the rows below list the denied roles, not the allowed ones.

## Pinned matrix (endpoints where at least one role is denied with 403)

Every other protected endpoint denies **no known** role at the authorization gate.
Source of truth is the test; this table is generated from it.

| Endpoint (under `api/v1/`) | Roles answered with 403 |
|---|---|
| `DELETE tenant-investigations/{investigationId:guid}/folder` | reviewer, publisher, admin, intruder |
| `DELETE tenant-investigations/{investigationId:guid}/tags/{tag}` | reviewer, publisher, admin, intruder |
| `DELETE tenant-saved-searches/{id:guid}` | reviewer, publisher, admin, intruder |
| `GET tenant-investigations/{investigationId:guid}/folder` | intruder |
| `GET tenant-investigations/{investigationId:guid}/tags` | intruder |
| `GET tenant-saved-searches` | reviewer, publisher, admin, intruder |
| `GET tenant-saved-searches/{id:guid}/versions` | reviewer, publisher, admin, intruder |
| `POST tenant-saved-searches` | reviewer, publisher, admin, intruder |
| `DELETE tenant-investigations/{investigationId:guid}/evidence-items/{itemId:guid}/bookmark` | reviewer, publisher, admin, intruder |
| `DELETE tenant-investigations/{investigationId:guid}/shares/{grantee}` | reviewer, publisher, admin, intruder |
| `GET tenant-audit-events` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-fetch-attempts` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-investigations` | intruder |
| `GET tenant-investigations/{id:guid}` | intruder |
| `GET tenant-investigations/{investigationId:guid}/bookmarks` | intruder |
| `GET tenant-investigations/{investigationId:guid}/evidence-items` | intruder |
| `GET tenant-investigations/{investigationId:guid}/evidence-items/comparison` | intruder |
| `GET tenant-investigations/{investigationId:guid}/evidence-items/{itemId:guid}/annotations` | intruder |
| `GET tenant-investigations/{investigationId:guid}/shares` | reviewer, publisher, admin, intruder |
| `GET tenant-publication-revisions` | admin, intruder |
| `GET tenant-publication-revisions/{id:guid}` | admin, intruder |
| `GET tenant-publication-revisions/{id:guid}/comments` | admin, intruder |
| `GET tenant-publication-revisions/{id:guid}/decisions` | admin, intruder |
| `GET tenant-publication-revisions/{id:guid}/disputes` | admin, intruder |
| `GET tenant-publication-revisions/{id:guid}/reviewer` | admin, intruder |
| `POST tenant-publication-revisions/{id:guid}/comments` | admin, intruder |
| `POST tenant-publication-revisions/{id:guid}/disputes` | admin, intruder |
| `POST tenant-publication-revisions/{id:guid}/disputes/{disputeId:guid}/resolve` | operator, analyst, admin, intruder |
| `DELETE tenant-publication-revisions/{id:guid}/reviewer` | operator, analyst, reviewer, admin, intruder |
| `PUT tenant-publication-revisions/{id:guid}/reviewer` | operator, analyst, reviewer, admin, intruder |
| `GET tenant-quality/publications` | admin, intruder |
| `GET tenant-quality/retrieval` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-quality/parsing` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-quality/coverage` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-quality/unsupported-claims` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/revision-status` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}` | operator, analyst, reviewer, publisher, intruder |
| `POST actions/seed/lifecycle` | analyst, intruder |
| `POST persistence/reset` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-answers/compose` | intruder |
| `POST tenant-answers/export` | intruder |
| `POST tenant-answers/serve-check` | intruder |
| `POST tenant-claims/chronology` | intruder |
| `POST tenant-claims/confidence` | intruder |
| `POST tenant-claims/relation-graph` | intruder |
| `POST tenant-evidence/statement-classification` | intruder |
| `POST tenant-investigations` | reviewer, publisher, admin, intruder |
| `POST tenant-investigations/{id:guid}/close` | reviewer, publisher, admin, intruder |
| `POST tenant-investigations/{id:guid}/reopen` | reviewer, publisher, admin, intruder |
| `POST tenant-investigations/{investigationId:guid}/evidence-items` | reviewer, publisher, admin, intruder |
| `POST tenant-investigations/{investigationId:guid}/evidence-items/batch` | reviewer, publisher, admin, intruder |
| `POST tenant-investigations/{investigationId:guid}/evidence-items/{itemId:guid}/annotations` | reviewer, publisher, admin, intruder |
| `POST tenant-publication-revisions` | reviewer, publisher, admin, intruder |
| `POST tenant-publication-revisions/{id:guid}/transitions` | admin, intruder |
| `POST tenant-raw-retrievals/{id:guid}/parses` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-raw-retrievals/{id:guid}/purge` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}/parses` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}/attestations` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}/retention-eligibility` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}/retention` | operator, analyst, reviewer, publisher, intruder |
| `PUT tenant-investigations/{investigationId:guid}/folder` | reviewer, publisher, admin, intruder |
| `PUT tenant-investigations/{investigationId:guid}/tags/{tag}` | reviewer, publisher, admin, intruder |
| `PUT tenant-saved-searches/{id:guid}` | reviewer, publisher, admin, intruder |
| `PUT tenant-raw-retrievals/{id:guid}/retention` | operator, analyst, reviewer, publisher, intruder |
| `GET tenant-raw-retrievals/{id:guid}/parses/{parseRunId:guid}/verification` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-raw-retrievals/{id:guid}/parses/{parseRunId:guid}/verification` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-sources` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-sources/{id:guid}/retrievals` | operator, analyst, reviewer, publisher, intruder |
| `POST tenant-sources/{id:guid}/refresh` | operator, analyst, reviewer, publisher, intruder |
| `POST workflow-audit/clear` | operator, analyst, reviewer, publisher, intruder |
| `PUT tenant-investigations/{investigationId:guid}/evidence-items/{itemId:guid}/bookmark` | reviewer, publisher, admin, intruder |
| `PUT tenant-investigations/{investigationId:guid}/shares/{grantee}` | reviewer, publisher, admin, intruder |
| `PUT tenant-publication-revisions/{id:guid}/visibility` | operator, analyst, reviewer, admin, intruder |
| `PUT tenant-sources/{id:guid}/fetch-policy` | operator, analyst, reviewer, publisher, intruder |

## Known gaps found while pinning (not fixed here)

1. ~~Unknown roles pass on legacy endpoints.~~ Fixed in #264: the default and
   fallback authorization policies require every role claim to be one of the
   five known roles, so an unknown, mixed or missing role answers 403 on every
   protected endpoint (`UnknownRoleGateTests`). Legacy endpoints still do not
   distinguish between known roles. `analyst` and the other known roles are
   unchanged, and `POST persistence/reset` and `POST workflow-audit/clear`
   remain admin-only (#237).
2. **Probe limitation.** The probe sends an empty JSON body. Endpoints that
   answer 400 from model binding do so before in-action role checks, so their
   role gating is not asserted by this matrix (rows with no denied role may
   still gate roles for valid bodies). A later slice should send valid bodies.
3. **Database-backed role checks** are now reached by a second test
   (`DatabaseBackedWorkflowRoleChecksArePinnedPerEndpoint`, #239) that seeds a
   case, claim, contradiction and review in a real PostgreSQL database
   (`VERITAS_TEST_POSTGRES`) and calls the 15 workflow action routes below as
   every role, from a valid starting status. Denied roles must not change the
   record; permitted roles must reach 200. Rows for these routes in the
   pinned table above show no denied role only because that probe uses an
   unreachable database; the real gating is:

   | Route (under `api/v1/`) | Policy action | Roles allowed (others denied) |
   |---|---|---|
   | `POST actions/cases/{id}/submit` | SubmitCase | operator, reviewer, publisher, admin |
   | `POST actions/cases/{id}/approve`, `reject` | ApproveCase, RejectCase | reviewer, publisher, admin |
   | `POST actions/cases/{id}/prepare`, `publish`, `hold` | PreparePublication, PublishCase, HoldCase | reviewer, publisher, admin |
   | `POST actions/contradictions/{id}/resolve` | ResolveContradiction | reviewer, publisher, admin |
   | `POST actions/reviews/{id}/complete` | CompleteReview | reviewer, publisher, admin |
   | `POST publication-workflow/cases/{id}/prepare`, `publish`, `hold` | PreparePublication, PublishCase, HoldCase | reviewer, publisher, admin |
   | `POST review-workflow/claims/{id}/send-to-review`, `return-for-edit` | SendClaimToReview, ReturnClaimForEdit | reviewer, publisher, admin |
   | `POST review-workflow/contradictions/{id}/escalate` | EscalateContradiction | reviewer, publisher, admin |
   | `POST review-workflow/reviews/{id}/reopen` | ReopenReview | reviewer, publisher, admin |

   `analyst` is denied everywhere and unknown roles are refused earlier by the gate; `operator` may only
   submit. Denied calls answer 403 with the role-policy message on every route, including
   the six `actions/cases/{id:guid}/...` routes (fixed in #241; an invalid
   transition answers 400). The record is unchanged on denial.
4. Requirement traceability for VER-P0-01 is recorded in
   `docs/verification/VER-P0-01.md` (#465); this document stays a characterization
   of current behavior and grants nothing.
