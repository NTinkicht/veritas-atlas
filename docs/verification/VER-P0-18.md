# Verification record: VER-P0-18

**Row:** PRODUCT.md section 3, VER-P0-18 (post-baseline persistence hardening and lifecycle: forward-only migration chain, retention/deletion policy, audit and immutability proof, production-safe backups, tested recovery, migrations for publication/workspace growth).
**Verdict:** NOT_VERIFIED (PARTIAL against the row). The migration chain, immutability triggers, backup/restore drill and retention policy/ledger are implemented and pass against real PostgreSQL. Two required categories have no evidence: audited deletion itself (no purge executor exists, so "retention/deletion under failure" cannot be tested) and a forward-migration rollback drill. See residual gaps.
**Evidence commit:** `f14dfa5` (main after #521). Main CI run on `f14dfa5`: 49016402677 (Veritas Atlas CI, success).
**Local run (this record):** `dotnet test` with `VERITAS_TEST_POSTGRES` set to a real local PostgreSQL, filtered to `MigrationChainTests`, `BackupRestoreDrillTests`, `RetentionDeletionGateTests`, `TenantRetentionRecordStoreTests`, `TenantRawRetrievalRetentionEndpointTests`, `TenantAuditEventStoreTests`: 47 passed, 0 failed, 0 skipped/inconclusive. `pg_dump`/`pg_restore` were on PATH, so the drill executed.
**CI caveat:** the CI workflow provisions no PostgreSQL and sets no `VERITAS_TEST_POSTGRES`, so the PostgreSQL-backed tests below report Inconclusive in CI; a green CI run is not execution evidence for them (same limitation as VER-P0-17 and VER-P0-19).
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it. A `NOT_VERIFIED` record does not change the row's status.

Production code: `apps/api/VeritasAtlas.Infrastructure/Migrations/` (31 forward migrations after `InitialCreate`, none edited in place), `apps/api/VeritasAtlas.Domain/Provenance/RetentionDeletionGate.cs`, `ITenantRetentionRecordStore` and its EF implementation, `TenantRawRetrievalRetentionController`, `docs/operations/BACKUP_RESTORE_RUNBOOK.md`.

## Traceability: required test category -> evidence

| Required category | Evidence |
|---|---|
| Versioned EF forward migration chain from baseline plus fresh DB | `MigrationChainTests.FreshMigrateAppliesEveryAssemblyMigrationInOrderAndLeavesNonePending`, `EveryMappedTableExistsAfterAFreshMigrate` (real PostgreSQL, own `*_migchain` database) |
| Checksum/replay | `MigrationChainTests.ReplayingMigrateIsANoOpAndKeepsTheHistoryUnchanged`, `ModelSnapshotHasNoDriftFromTheMigrations`, `ADroppedHistoryRowIsDetectedAsAPendingMigration` (negative control) |
| Backup/restore drill | `BackupRestoreDrillTests.RestoredDatabaseKeepsRowsMigrationHistoryAndImmutability`: pg_dump to pg_restore into a fresh database; identical migration history and audit rows, no pending migration, append-only triggers still refuse UPDATE/DELETE/TRUNCATE, tenant-scoped reads preserved, restored guard-trigger set equals the migrated set (`CollectionAssert.AreEquivalent`, so a new migration trigger missing from the list fails the drill). Procedure: `docs/operations/BACKUP_RESTORE_RUNBOOK.md` |
| Tenant constraints | `TenantRetentionRecordStoreTests.ForeignAndUnknownRetrievalsAreNotFoundAndTenantsAreIsolated`, `TenantAuditEventStoreTests.AppendsAndListsOnlyTheCallerTenantsEvents`; endpoint tests below |
| Immutable historical evidence | schema-level refusals: `TenantAuditEventStoreTests.SchemaRefusesInvalidRowsAndAnyMutation`, `TenantRetentionRecordStoreTests.DatabaseRefusesTamperingGapsForeignParentsAndShorteningOverRealPostgres`, plus the trigger set asserted by the drill |
| Retention policy | `RetentionDeletionGateTests` (pure gate, fail closed): elapsed window allowed, inclusive boundary, window not elapsed, missing end, immutable kinds never deletable, unknown kind, legal hold, live reference, missing audit trail, tenant mismatch, missing operation id, precedence, null request |
| Retention ledger and API | `TenantRetentionRecordStoreTests.AppendsGaplessVersionsReplaysIdenticalRequestsAndNeverShortensTheWindow`, `ConcurrentAppendsCannotForkTheVersionChain`; `TenantRawRetrievalRetentionEndpointTests` (admin-only, tenant-scoped, identical 404 for foreign/unknown, eligibility report never allows or mutates, history without secrets) |
| Audit of retention changes | each appended retention version writes its `retention.recorded` audit event in the same transaction (store tests above) |
| Audited deletion under failure | **No evidence** (gap 1) |
| Rollback drill | **Partial** (gap 2) |

## Residual gaps (deliberately not claimed)

1. **No purge executor.** Retention is a policy gate plus an append-only retention ledger; the controller and store state they never delete. "Audited retention/deletion under failure" therefore has no executable path to test, and the gate's `Allow` outcome is not wired to any delete. This needs a feature slice (a purge path that consults the gate, audits in the same transaction and rolls back on failure) before the row can be VERIFIED.
2. **Rollback drill is restore-only.** The runbook's rollback is restore-into-new-database, which the drill proves. A failed forward migration followed by restore of the last verified backup is not exercised, and no down migrations exist by design.
3. **Backup scheduling and encrypted off-host storage** are infrastructure concerns that need an owner decision (runbook scope note); only the procedure and verification are covered.
4. **Not run in CI** (see caveat): the migration chain and drill execute only where PostgreSQL is provisioned. Adding a PostgreSQL service to the workflow edits `.github/**` (owner-protected).
5. Growth migrations for publication/workspace are covered by the same chain and drill tests; no separate large-data migration or lock-duration test exists.
