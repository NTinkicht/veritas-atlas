# Verification record: VER-P1-01

**Row:** PRODUCT.md section 3, VER-P1-01 (saved and versioned searches, investigation tags, folders, batch import and analyst annotations; required tests: search consistency, import idempotency, concurrency, permission and bulk performance).
**Verdict:** NOT_VERIFIED. Idempotency, concurrency, permission/tenant isolation and the bulk boundary are covered by passing real-PostgreSQL tests; "search consistency" and measured bulk performance have only partial evidence (see residual gaps). A `NOT_VERIFIED` record does not change the row's status.
**Evidence commit:** `f993a31` (main) plus the test added by this change. Main CI run for that commit is on the PR.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Api/Controllers/TenantSavedSearchesController.cs` (create, list, versioned update with `expectedVersion`, `/versions`, delete), `TenantInvestigationTagsController.cs`, `TenantInvestigationFoldersController.cs`, `TenantInvestigationAnnotationsController.cs`, `TenantInvestigationEvidenceItemsController.cs` (`POST .../evidence-items/batch`, `MaxBatchSize` 50), the matching `Ef*Store` services in `apps/api/VeritasAtlas.Infrastructure/Services/`, and the web panel `apps/web/veritas-atlas-web/src/components/SavedSearchesPanel.tsx`.

## Traceability: required test category -> test evidence

All files are under `tests/VeritasAtlas.Api.Tests/`. "PG" tests run only when `VERITAS_TEST_POSTGRES` is set and must show 0 skipped.

| Required category | Test evidence |
|---|---|
| Permission (roles, tenant, share) | Each suite has `RefusedCallersNeverReachTheStore` (or `RefusedCallersAndInvalidInputNeverReachTheStore`) and an `UnauthorizedInvestigationCallers...` test; `AuthorizationMatrixTests.cs` pins the saved-search, tag and annotation routes as author-only (reviewer, publisher, admin, intruder denied); `TenantInvestigationAnnotationTests.OnlyCreatorAndActiveGranteesCanAnnotateOrReadOverRealPostgres` |
| Tenant isolation / privacy | PG: `SavedSearchesArePrivateCappedAndAuditedOverRealPostgres`, `TagsArePrivateAuditedAndTenantIsolatedOverRealPostgres`, `FoldersArePrivateAuditedAndTenantIsolatedOverRealPostgres`, `AddReplayAuditOrderingAndCrossTenantDenialOverRealPostgres`, `DatabaseRefusesCrossTenantRepointedAndMalformedTagsOverRealPostgres`, `DatabaseRefusesCrossTenantRepointedAndMalformedFoldersOverRealPostgres`; batch: `BatchIsAtomicIdempotentAndAuditedOverRealPostgres` (unknown, cross-tenant evidence and cross-tenant investigation return identical 404 bodies) |
| Versioning | PG: `SavedSearchVersionsAreOptimisticPrivateAndAuditedOverRealPostgres` (stale `expectedVersion` -> 409, history, audit of effective writes only) |
| Concurrency | PG: `ConcurrentEditsOfOneVersionAdmitExactlyOneAndTheVersionCapHoldsOverRealPostgres`, `ConcurrentCreatesCannotExceedThePerSubjectCapOverRealPostgres`, `ConcurrentAddsCannotExceedThePerInvestigationCapOverRealPostgres`, `ClearWaitsForTheSubjectFolderLockSoItCannotRaceASetOverRealPostgres`, `ConcurrentIdenticalAnnotationsStoreExactlyOneRowOverRealPostgres`, `ConcurrentOverlappingBatchesCollectEachEvidenceOnceOverRealPostgres`, `RepeatedOverlappingBatchRoundsNeverDeadlockOverRealPostgres` |
| Import idempotency | PG: `BatchIsAtomicIdempotentAndAuditedOverRealPostgres` (replay writes nothing, mixed batch collects only new rows, note conflict and unknown evidence write nothing, one audit event per collected item); annotation replay in `AddReplayAuditOrderingAndCrossTenantDenialOverRealPostgres`; closed investigations: `ClosedInvestigationRefusesBatchAndReopenAllowsItOverRealPostgres`, tag and folder equivalents |
| Input validation | `InvalidBodiesAreRefusedBeforeTheStore`, `InvalidUpdateBodiesAreRefusedBeforeTheStore`, `InvalidTagsAreRefusedBeforeTheStoreAndCaseIsFolded`, `InvalidNamesAreRefusedBeforeTheStore`, `RefusedCallersAndInvalidBatchesNeverReachTheStore` (batch size 0 and `MaxBatchSize + 1`, duplicates), `MaxLengthIncompressibleMultibyteTextIsStoredAndReplayedOverRealPostgres`, `SchemaIsAppendOnlyAndGuardsReferencesOverRealPostgres` |
| Bulk performance (boundary) | PG, added by this change: `MaximumSizeBatchCommitsAtomicallyAndReplaysWithoutWritesOverRealPostgres` (a full 50-entry batch commits in input order within a generous 30 s regression bound, 50 rows and 50 audit events, a full replay writes nothing, and one unknown entry in a full batch writes nothing). The bound guards against pathological per-row behaviour; it is not a latency SLO |
| Search consistency | Saved definitions are validated on write (`InvalidBodiesAreRefusedBeforeTheStore`); the search itself is exercised by `EvidenceSearchTests.cs`. See residual gap 1 |

## Residual gaps

1. **Search consistency (partial):** the API stores a saved-search definition (query plus filters) but does not execute it; the web panel replays the definition through the evidence-search endpoint. No test proves that a stored definition returns the same hits as the equivalent direct search, nor that tag or folder membership interacts with search. An in-repo slice should add an API-level equivalence test (create a saved search, replay its fields against `TenantEvidenceSearchController`, assert identical hit sets).
2. **Bulk performance:** only a regression bound at the 50-entry batch limit exists. Measured p95 under load, capacity and queue saturation belong to VER-P1-07 (status PLANNED).
3. **Frontend:** `SavedSearchesPanel.test.tsx` and `savedSearches.test.ts` exist but were not re-run or audited for this record.
4. This record covers VER-P1-01 only; no other row is claimed.
