# Backup and restore runbook (VER-P0-18)

Scope: the Veritas Atlas PostgreSQL database. Backup scheduling and storage are provider/infrastructure concerns and need a separate owner decision before any paid service is used; this runbook defines the procedure and the proof a restore must meet.

## Backup

1. Take a logical backup with `pg_dump --format=custom --no-owner --file <backup>.dump <database>` using a read-only role. Never put the password on the command line; use `PGPASSWORD` or a `.pgpass` file.
2. Store the dump encrypted and outside the database host. It holds tenant evidence and audit data: treat it as production data, never commit it, and never copy it into a test or staging environment.
3. Capture a verification manifest that describes exactly the dump's snapshot, and store it with the dump (same encrypted location, same retention). Open one `psql` session, `BEGIN ISOLATION LEVEL REPEATABLE READ;`, run `SELECT pg_export_snapshot();`, and, while that session stays open, run `pg_dump --snapshot=<id>` as in step 1 and, in the same session, compute the manifest: the full ordered `__EFMigrationsHistory` rows (`MigrationId`, `ProductVersion`), the `tenant_audit_events` row count and a content checksum over its ordered rows. Only then end the session. Events accepted after that snapshot are not in the dump and not in the manifest.

## Restore

1. Create an empty database (never restore over a live one): `CREATE DATABASE <restored>`.
2. `pg_restore --no-owner --exit-on-error --dbname <restored> <backup>.dump`.
3. Do not run `dotnet ef database update` before verifying; a restore must need no further migration.

## Verification (must all hold before the restored copy is used)

- `__EFMigrationsHistory` equals the migration history recorded in the backup's manifest.
- `tenant_audit_events` row count and content checksum equal the backup's manifest. Compare against the manifest, never against the current source: the source may have accepted newer events since the dump, or may be lost. The source is only a cross-check while it is still available and quiesced.
- `GetPendingMigrations()` is empty for the restored database.
- The append-only triggers are present: `UPDATE`, `DELETE` and `TRUNCATE` on `tenant_audit_events` fail with SQLSTATE `55000`.
- Tenant-scoped reads still return only the owning tenant's rows.
- Every guard trigger (`tr_*`: append-only, immutable, no-truncate and state guards across the evidence, investigation, publication and audit tables) exists, is enabled and has the same definition and function body as in the backup: compare `pg_get_triggerdef` and `pg_get_functiondef` of all non-internal triggers. A restore that lost one would make historical evidence mutable.

The automated drill is `BackupRestoreDrillTests` in `tests/VeritasAtlas.Api.Tests`. Run it with `VERITAS_TEST_POSTGRES` pointing at a disposable PostgreSQL (the role needs `CREATEDB`) and `pg_dump`/`pg_restore` on `PATH`; it creates and drops its own `*_drill_src` and `*_drill_restored` databases.

## Applying forward migrations

Migrations are forward-only (no down migrations). Apply them to a database that has a verified backup (Backup and Verification above), never to a restore you have not verified.

1. **Classify the pending migrations.** A migration that only creates new tables, indexes on new tables and constraints between new tables takes no lock that blocks readers of existing tables and rewrites nothing (proved over the workspace and publication growth windows by `GrowthMigrationLockTests.GrowthWindowAppliesUnderALiveReaderWithoutRewritingExistingTables`). A migration that issues `ALTER TABLE` on an existing table (for example `SavedSearchVersions`, `RawRetrievalPurge`) takes a brief `ACCESS EXCLUSIVE` lock and queues behind any open reader transaction, and new readers then queue behind it.
2. **Never wait unbounded for that lock.** Run the migration with a short session `lock_timeout` (for example `PGOPTIONS='-c lock_timeout=5s'` or `Options=-c lock_timeout=5s` in the connection string). When the lock cannot be taken the migration fails with SQLSTATE `55P03`, stays pending and changes nothing (`GrowthMigrationLockTests.ControlAnAlterOfAnExistingTableIsBlockedByTheSameReaderAndAppliesAfterIt`).
3. **Retry a bounded number of times.** On `55P03` wait for the long-running readers to finish (inspect `pg_stat_activity` for `idle in transaction` sessions), then retry, at most 5 attempts spaced at least 30 seconds apart. If it still fails, stop and schedule a maintenance window; do not raise `lock_timeout`, terminate other sessions or edit `__EFMigrationsHistory`.
4. **Verify after applying.** Do not use the restore equality checks above: they compare against the pre-migration backup manifest, and a successful migration legitimately adds `__EFMigrationsHistory` rows and may replace guard function bodies (`RawRetrievalPurge` does). Instead check that `GetPendingMigrations()` is empty, `__EFMigrationsHistory` equals the backup's rows plus exactly the expected target migrations, every `tr_*` guard trigger is present and enabled with the definition the target migration specifies, the `tenant_audit_events` row count and checksum are unchanged (migrations must not touch audit rows), and the append-only checks still fail with SQLSTATE `55000`.
5. **If a step fails after committing damage,** follow Rollback below: restore the last verified backup into a new database (`ForwardMigrationRollbackDrillTests`).

Out of scope here: timing a migration over production-sized data. That needs a production-like copy and is an operations decision.

## Rollback

If verification fails, discard the restored database and keep serving from the source; do not patch the restored copy. If a forward migration must be rolled back, restore the last verified backup into a new database, verify it as above, then repoint the application.
