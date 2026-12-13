# Organization administration design (VER-P1-08, slice 1)

Status: design only (PRODUCT.md section 3 `VER-P1-08`, section 6 decision 6). No code, migration or
configuration changes accompany this document, and it grants no permission. Every later slice
cites the section it implements and must keep `AuthorizationMatrixTests` and
`DefaultAuthenticatedEndpointTests` green, updating the pinned matrix together with the code.

## 1. Current state (verified against main)

| Concern | Today | Evidence |
|---|---|---|
| Identity | Four fixture users with a single role each and one synthetic tenant; usable only in Development (`IsFixtureUsername`). No persisted accounts, no password storage, no onboarding. | `apps/api/VeritasAtlas.Api/Infrastructure/Auth/DevUserStore.cs`, `AuthController.cs` (`POST api/v1/auth/login`, attempt guard) |
| Organization | A tenant is only a signed `tenant` claim; there is no organization row. Every `tenant-*` route filters by the claim and answers a foreign id with 404. | `docs/architecture/AUTHORIZATION_MATRIX.md` (tenant scope, owner decision A) |
| Roles | `operator`, `analyst`, `reviewer`, `publisher`, `admin`; exactly one known role per principal; unknown or extra roles are refused 403 before any controller runs. | `AUTHORIZATION_MATRIX.md`, `KnownRoles` |
| Revocation | Access tokens can be revoked (`RevokedAccessTokens`). | `VeritasAtlasDbContext.cs` |
| Audit | Append-only tenant audit events, admin-read only (`GET tenant-audit-events`). | `TenantAuditEventsController.cs` |
| Retention | Admin-only versioned retention records and a read-only deletion dry run (`RetentionDeletionGate`); nothing is deleted by the API. | `TenantRawRetrievalRetentionController.cs`, `RetentionDeletionGate.cs` |
| Export | Per-report citation-preserving export only (VER-P1-05); no tenant-wide export. | `TenantAnswerReportComposeController.cs`, `PublicPublicationsController.cs` |
| Moderation, usage policy, onboarding | Absent. | repository search for the terms |

## 2. Design principles

1. **Tenant from the token only.** No admin route accepts a tenant id in a path, query or body. A
   platform-level (cross-tenant) operator role is explicitly out of scope; support access is
   covered in section 8 and never reads tenant content.
2. **Admin only, least privilege.** Every operation below is admin-only unless stated; a new role
   is not introduced. An admin never gains lifecycle powers (the matrix already denies admin the
   publication transitions and visibility changes) and cannot act on its own membership in a way
   that removes the last admin.
3. **Fail closed.** Unknown role, blank subject, missing tenant, unknown member and foreign
   tenant member answer identically (403 for the gate, 404 for objects), without an existence oracle.
4. **Append-only history and audit.** Every effective write appends one tenant audit event
   (no secrets, no bodies); idempotent replays and no-ops append none, as in existing slices.
5. **Idempotent writes.** Each write carries a client operation id; a replay with the same body is
   a no-op, a different body on that id is a 409 key conflict.
6. **No external providers, no spend.** No email, SMS, push, identity provider or paid service.
   Invitations are in-app tokens delivered out of band by the admin.

## 3. Target model

Forward-only migrations, split across slices (section 9).

- `Organization` (one row per tenant id): display name, created-at, `usage_policy_version`,
  `state` (`Active`, `Suspended`). The tenant id equals the existing claim value.
- `OrganizationMember`: tenant id, subject (as in the token), single role from the existing five,
  state (`Invited`, `Active`, `Deactivated`), version. Unique (tenant, subject). Persisted login
  credentials are a separate later decision (section 10, Q1); until then identity stays as is.
- `OrganizationInvitation`: tenant id, subject, role, hashed single-use token, expiry,
  `Pending|Accepted|Revoked|Expired`. Only the hash is stored; the token is shown to the admin once.
- `UsagePolicy`: versioned text plus numeric limits (comment size and count caps already exist;
  this adds per-tenant ceilings that may only tighten global caps). Acceptance is recorded per
  member and version.
- `ModerationAction`: append-only record (tenant, target kind and id, reason code, actor, time)
  for hiding or restoring tenant-internal content (comments, annotations). Moderation never edits
  or deletes the original row and never touches published public content (withdrawal stays in the
  publication lifecycle).
- Retention and export reuse VER-P0-18 records; see section 6.

## 4. Operations and authorization

All routes sit under `api/v1/tenant-admin/` (new prefix, admin only, 403 for every other known
role and for `intruder`, pinned in the matrix), except two member-scoped operations that live under
`api/v1/tenant-member/`: accepting an invitation and recording policy acceptance. These are
authorized by the rules in the table (invitee or the member themself), never by the admin role, so
non-admin members can complete onboarding; they still derive the tenant from stored state only.

| Operation | Rule | Audit event |
|---|---|---|
| List members | admin; counts and paging bounded; never returns credential material | none (read) |
| Invite member (subject, role) | admin; role must be one of the five; cannot invite an existing active subject; token stored hashed with expiry <= 7 days | `member_invited` |
| Revoke invitation | admin; only `Pending` | `invitation_revoked` |
| Accept invitation | the invitee, authenticated, token matches hash, not expired, single use; tenant from the invitation, never from the request | `member_activated` |
| Change role | admin; one role only; refuse demoting or deactivating the last active admin (`last_admin`); an admin cannot change its own role; a role change revokes the member's outstanding tokens, and authorization resolves the current persisted membership role on every request (token role claims are never trusted alone), so a stale admin token and a re-login both yield the persisted role | `member_role_changed` |
| Deactivate / reactivate | admin; deactivation revokes the member's outstanding tokens; refuse last admin | `member_deactivated`, `member_reactivated` |
| Publish usage policy version | admin; strictly increasing version; limits may only tighten global caps | `usage_policy_published` |
| Record policy acceptance | the member themself, current version only | `usage_policy_accepted` |
| Moderate content | admin; reason code from a closed list; append-only; original preserved | `content_moderated`, `content_restored` |
| Suspend organization | admin; reads continue, all writes refused with a stable reason (`organization_suspended`), except resume; resume is an admin operation exempt from the suspension gate and is the only write an admin can perform while suspended | `organization_suspended`, `organization_resumed` |

## 5. Onboarding

New tenant creation is not an API operation in this lane: a tenant and its first admin are
provisioned by configuration by the owner (no secrets in the repository). After that, the
first admin uses the invitation flow. Acceptance requires acceptance of the current usage policy
version before any non-read workflow route is allowed for the member (gate at the authorization
layer, fail closed when the member row is missing or not `Active`).

## 6. Retention and export controls

- Retention continues to be policy input only: admin records legal hold and retain-until via the
  VER-P0-18 endpoints; `RetentionDeletionGate` remains the only deletion authority and deletion
  stays a separate, explicitly approved slice with its own dry-run-first test suite.
- A tenant export (admin only) streams the tenant's own non-secret records as JSON lines:
  members (subject, role, state), policy versions, moderation actions, audit events, publication
  revisions and their citations. It excludes credentials, token hashes, raw retrieval bytes and
  other tenants' rows, is size-bounded (refuses with a stable reason above the cap), is audited
  (`tenant_export_requested`, counts only) and reproducible: the same state yields byte-identical
  output (ordering by id), pinned by a fixture test like VER-P1-05.
- Account/organization deletion is out of scope until the retention gate has an approved purge path.

## 7. Abuse cases and required test plan

Every case is asserted with the refusal reason, against real PostgreSQL where it touches stored state:

1. Every non-admin role and `intruder` is refused on every `tenant-admin` route (the two `tenant-member` operations are covered by tests 3 and by an onboarding test that a non-admin invitee completes accept and policy acceptance), and the store is
   never reached (positive control for admin in each suite).
2. Tenant tampering: tenant id in path, query or body is ignored or refused; foreign member id
   answers the same 404 as an unknown id.
3. Privilege escalation: self role change, inviting an admin as a non-admin, replaying or
   forging an invitation token, an expired, revoked or reused token, a token for another tenant.
4. Last admin: concurrent demote/deactivate of the final two admins leaves exactly one (advisory
   lock per tenant, as in the comment store); sequential attempt on the last refuses `last_admin`.
5. Idempotency and conflicts: replay with same operation id is a no-op, different body is 409,
   no duplicate audit events.
6. Moderation never alters or deletes the original row and never exposes content to the public reader.
7a. Demote-then-call: after an admin is demoted, the revoked bearer is refused with 401 (token revocation fails authentication, as in the logout revocation tests) and a freshly issued token whose persisted role is no longer admin is refused with 403 and the role reason on an admin route, with a positive control before the demotion.
7. Suspension refuses writes with `organization_suspended` and still permits reads and export; a suspend-then-resume test proves the admin resume operation succeeds while suspended and writes work again afterwards.
8. Export: excludes secrets and foreign tenants, is bounded and byte-reproducible; refused for non-admin.
9. Audit: one event per effective write, none for refused or replayed calls, no tokens or bodies in events.
10. Deactivated member's existing token stops working (revocation list), verified end to end.

## 8. Support boundary

Support staff have no application role and no cross-tenant read. Diagnosis uses the admin's own
tenant export and audit events shared by the customer admin; platform database access follows the
deployment owner's procedures and is outside this repository and this lane.

## 9. Slice plan

Each slice is at most about 400 changed lines (source plus tests); only one open slice may touch
migrations or the model snapshot at a time.

1. This document.
2. Organization and member tables (migration), read-only `GET members`, matrix and audit tests.
3. Invitation issue/revoke/accept with hashed tokens; escalation and token abuse tests.
4. Role change and deactivate/reactivate with last-admin lock and token revocation.
5. Usage policy versions, acceptance gate, tightening-only limits.
6. Moderation actions and the content-hiding read filter.
7. Organization suspension.
8. Tenant export with reproducibility fixture.
9. Frontend admin page on the canonical React app, then the combined administrative abuse suite
   and `docs/verification/VER-P1-08.md`.

## 10. Open questions for the owner

- Q1: persisted credentials and password policy versus an external identity provider. An external
  provider is a service decision and money question; this design assumes neither and keeps
  token issuance unchanged until decided.
- Q2: whether a deployment ever needs a platform-level operator role for provisioning tenants.
  The safer default adopted here is configuration-provisioned tenants and no such role.
