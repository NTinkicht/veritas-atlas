# Verification record: VER-P0-01

**Row:** PRODUCT.md section 3, VER-P0-01 (roles, project/tenant scope, trust model, workflow, permitted sources, jurisdictions and freshness policy).
**Verdict:** VERIFIED
**Evidence commit:** `7b5aa9f` (main after #464); commit range of the row's work: `e9055fa`..`efedfda` (#155, #236, #239, #241, #264).
**CI:** Veritas Atlas CI run 47637079322 on `7b5aa9f`, success. Local run for this record: see the PR body (exact counts).
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

## Traceability: row clause -> contract -> test

| Clause of the row | Contract / document | Test evidence |
|---|---|---|
| Roles (operator, analyst, reviewer, publisher, admin) and unknown-role handling | `docs/architecture/AUTHORIZATION_MATRIX.md` (Roles and trust model) | `tests/VeritasAtlas.Api.Tests/UnknownRoleGateTests.cs` (unknown, mixed and missing roles answer 403 at the gate; every known role passes) |
| Authorization matrix (role by endpoint) | `docs/architecture/AUTHORIZATION_MATRIX.md` (Pinned matrix) | `tests/VeritasAtlas.Api.Tests/AuthorizationMatrixTests.cs` (every protected endpoint called as every role plus an unknown role; database-backed workflow routes called as every role against real PostgreSQL) |
| Negative permission vectors (denied role changes nothing) | `docs/architecture/AUTHORIZATION_MATRIX.md` (Known gaps 3) | `tests/VeritasAtlas.Api.Tests/WorkflowRoleNegativeVectorsTests.cs`, `tests/VeritasAtlas.Api.Tests/DestructiveEndpointAuthorizationTests.cs` |
| Deny by default, anonymous surface is an exact allow-list | `docs/architecture/AUTHORIZATION_MATRIX.md` (Authentication) | `tests/VeritasAtlas.Api.Tests/DefaultAuthenticatedEndpointTests.cs`, `tests/VeritasAtlas.Api.Tests/JwtSessionSecurityTests.cs` |
| Project/tenant scope: tenant is a signed claim, cross-tenant ids look unknown | `docs/architecture/AUTHORIZATION_MATRIX.md` (Tenant scope) | `tests/VeritasAtlas.Api.Tests/TenantSourceRegistryTests.cs`, `tests/VeritasAtlas.Api.Tests/TenantPublicationRevisionEndpointTests.cs` |
| Trust model: approved is not public, only an explicitly PUBLISHED public-scope revision reaches the anonymous reader | `docs/architecture/AUTHORIZATION_MATRIX.md` (Product workflow) | `tests/VeritasAtlas.Api.Tests/PublicVisibilityWritePathTests.cs`, `tests/VeritasAtlas.Api.Tests/PublicPublicationReaderEndpointTests.cs`, `tests/VeritasAtlas.Api.Tests/PublicationLifecycleTests.cs` |
| Product workflow (query, evidence, claims, review, publication) | `docs/architecture/AUTHORIZATION_MATRIX.md` (Product workflow and who may act) | `tests/VeritasAtlas.Api.Tests/PublicationLifecycleTests.cs`, `tests/VeritasAtlas.Api.Tests/WorkflowRoleNegativeVectorsTests.cs` |
| Permitted sources and jurisdictions | `docs/architecture/FIRST_SOURCE_POLICY.md` (UK legislation, owner-delegated decision #155) | `tests/VeritasAtlas.Api.Tests/FirstSourcePolicyTests.cs`, `tests/fixtures/first_source_policy_v1.json` |
| Freshness policy | `docs/architecture/SOURCE_FRESHNESS_CONTRACT.md` | `tests/test_source_freshness_vectors.py`, `tests/fixtures/source_freshness_vectors_v1.json` |
| Evidence identity and provenance contract it relies on | `docs/EVIDENCE_PROVENANCE_CONTRACT.md` | `tests/test_evidence_provenance_vectors.py` |

## Residual gaps against the row's test column

1. The matrix probe sends an empty JSON body, so in-action role checks behind model binding are not pinned by the matrix itself; the database-backed second probe and the per-feature endpoint tests above cover the lifecycle routes. Not a blocker for this row; tracked in `docs/architecture/AUTHORIZATION_MATRIX.md` (Known gaps 2).
2. Legacy non-tenant endpoints (cases, claims, sources) predate the tenant model and stay unscoped until VER-P0-18; they still require an authenticated known role.
3. This record verifies VER-P0-01 only. VER-P0-02 (rate limits, token expiry) and every other row are separate WUs and are not claimed here.

## Guard

`tests/VeritasAtlas.Api.Tests/VerificationRecordTests.cs` fails if this record loses its verdict line or cites a path that no longer exists.
