# Verification record: VER-P1-02

**Row:** PRODUCT.md section 3, VER-P1-02 (collaborative workspace, reviewer assignment, tracked editorial decisions and dispute resolution; required tests: role isolation, conflicting edits, comment history, notification de-duplication).
**Verdict:** NOT_VERIFIED. Role isolation, conflicting edits and comment history are covered by passing real-PostgreSQL tests. Notification de-duplication cannot be verified because no notification feature exists in the API. No row status is changed by this record.
**Evidence commit:** current `main` plus the concurrency test added by this change.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Api/Controllers/TenantPublicationReviewerAssignmentsController.cs`, `TenantPublicationCommentsController.cs`, `TenantPublicationDecisionsController.cs`, `TenantPublicationDisputesController.cs`, and the `EfTenantPublication{ReviewerAssignment,Comment,Dispute}Store` / revision store under `apps/api/VeritasAtlas.Infrastructure/Services/`.

## Traceability: required test category -> test evidence

All files are under `tests/VeritasAtlas.Api.Tests/`. "PG" tests run only when `VERITAS_TEST_POSTGRES` is set and must show 0 skipped.

| Required category | Test evidence |
|---|---|
| Role isolation | `AuthorizationMatrixTests.cs` pins the reviewer PUT/DELETE as publisher-only (operator, analyst, reviewer, admin, intruder denied) and the comment, decision, dispute and reviewer GET routes as denied to admin and intruder. Each suite has `RefusedCallersAndBadBodiesNeverReachTheStore` (or `RefusedCallersNeverReachTheStore`) with a positive control. PG: `AssignmentLifecycleAuditAndRefusalsRunOverRealPostgres` (analyst 403, self-review 403 `self_review_denied`, foreign tenant and unknown id answer 404 identically), `DatabaseRefusesAuthorCrossTenantAndRepointedAssignmentsOverRealPostgres`, `DatabaseRefusesCrossTenantMalformedAndMutatedCommentsOverRealPostgres`, `DatabaseRefusesCrossTenantUnknownDecisionAndIllegalMutationsOverRealPostgres`, `DecisionHistoryRunsOverRealPostgres` (cross-tenant and unknown ids identical). |
| Conflicting edits | PG: `AssignmentWaitsForAConcurrentDecisionAndThenRefusesOverRealPostgres`; `ConcurrentDoubleResolveYieldsExactlyOneResolutionOverRealPostgres` (disputes); `TenantPublicationRevisionStoreTests.OnlyOneOfTwoRacingWritersApplies` (transitions); stale `expectedVersion` with another operation id answers 409 in `TenantPublicationRevisionEndpointTests`; comment idempotency key conflict 409 in `CommentHistoryRunsOverRealPostgres`. Added by this change: `ConcurrentCommentsCannotExceedTheCapAndOneKeyStoresOneRowOverRealPostgres` (six racing adds of one client key store one row, five replays, a different body on that key is a key conflict; six racing distinct adds at cap-1 admit exactly one and refuse five with `LimitReached`; final count equals `MaxPerRevision`; audit events match stored rows). It exercises the per-(tenant, revision) advisory lock in `EfTenantPublicationCommentStore`; before this change the cap and key were proven only sequentially. |
| Comment history | PG: `CommentHistoryRunsOverRealPostgres` (append order, replay, key conflict, audit without body, all roles read), `PerRevisionCapRefusesTheNextCommentOverRealPostgres`, `WorstCaseUnicodeEscapedCommentIsAcceptedAndOversizedBodiesAreRefused`; append-only database guards (UPDATE/DELETE/TRUNCATE refused with 55000) in `DatabaseRefusesCrossTenantMalformedAndMutatedCommentsOverRealPostgres`; decision history in `DecisionHistoryRunsOverRealPostgres`; dispute history in `DisputeLifecycleRunsOverRealPostgres`. |
| Notification de-duplication | Not covered: no notification, email, queue or push code exists in `apps/api` (searched for "notif"). Only audit events are written, one per effective write; replays and no-op clears write none (asserted in the assignment and comment tests). |

## Residual gaps

1. **Notification de-duplication (not implemented):** no notifications are produced, so this required category has nothing to test. It needs a product decision (channel, recipients, delivery guarantees) and an implementing slice before this row can be VERIFIED.
2. **Frontend:** `PublicationCommentsPanel.test.tsx`, `PublicationDecisionsPanel.test.tsx` and the dispute/assignment client tests exist but were not re-run or audited for this record.
3. **Closed by #555** (was: mutation proof missing). At `a356028`, removing the `pg_advisory_xact_lock` call from `EfTenantPublicationCommentStore.AddAsync` left `ConcurrentCommentsCannotExceedTheCapAndOneKeyStoresOneRowOverRealPostgres` green in 3 of 3 runs: the racers never interleaved, so the test did not detect the race. The test now injects a gated `TimeProvider` (`RacerGateClock`), read by the store after its existence and cap checks and before its write, that holds each arriving racer until all six arrive or 2 s pass, and asserts only one racer per phase reaches the write step. Against the lock-removed mutant it now fails (1 failed: `23505` duplicate client key in the same-key phase); with the lock the `TenantPublicationCommentTests` class passes 6/6 in 3 of 3 runs, 0 skipped, over real PostgreSQL 16.
4. This record covers VER-P1-02 only; no other row is claimed.

## Commands run

`dotnet build -c Release VeritasAtlas.slnx` (0 errors); `dotnet test -c Release --no-build VeritasAtlas.slnx --filter FullyQualifiedName~TenantPublication` with `VERITAS_TEST_POSTGRES` set: Passed 36, Failed 0, Skipped 0.
