using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VeritasAtlas.Infrastructure.Persistence;

#nullable disable

namespace VeritasAtlas.Infrastructure.Migrations
{
    // VER-P0-18 slice 1 (#554). The generated Designer file is omitted to keep the PR reviewable; the model snapshot stays authoritative.
    [DbContext(typeof(VeritasAtlasDbContext))]
    [Migration("20261119090000_RawRetrievalPurge")]
    public partial class RawRetrievalPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<byte[]>(
                name: "raw_bytes", table: "tenant_raw_retrievals", type: "bytea", nullable: true,
                oldClrType: typeof(byte[]), oldType: "bytea");
            migrationBuilder.AddColumn<DateTime>(
                name: "purged_at_utc", table: "tenant_raw_retrievals", type: "timestamp with time zone", nullable: true);

            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_byte_length_matches_bytes;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals ADD CONSTRAINT ck_tenant_raw_retrievals_byte_length_matches_bytes CHECK (raw_bytes IS NULL OR byte_length = octet_length(raw_bytes));");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals ADD CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes CHECK (raw_bytes IS NULL OR content_sha256 = encode(sha256(raw_bytes), 'hex'));");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals ADD CONSTRAINT ck_tenant_raw_retrievals_purge_marker_matches_bytes CHECK ((raw_bytes IS NULL) = (purged_at_utc IS NOT NULL));");

            // The existing row trigger and truncate trigger keep their names and keep calling this function. It now
            // admits exactly one UPDATE: raw_bytes NOT NULL -> NULL with purged_at_utc NULL -> NOT NULL and every
            // other column unchanged. Every other UPDATE, every DELETE and TRUNCATE are still refused.
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION tenant_raw_retrievals_immutable() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'UPDATE'
     AND OLD.raw_bytes IS NOT NULL AND NEW.raw_bytes IS NULL
     AND OLD.purged_at_utc IS NULL AND NEW.purged_at_utc IS NOT NULL
     AND (NEW.tenant_id, NEW.id, NEW.source_entry_id, NEW.idempotency_key, NEW.final_uri, NEW.content_sha256,
          NEW.byte_length, NEW.evidence_reference, NEW.retrieved_at_utc, NEW.created_at_utc)
         IS NOT DISTINCT FROM
         (OLD.tenant_id, OLD.id, OLD.source_entry_id, OLD.idempotency_key, OLD.final_uri, OLD.content_sha256,
          OLD.byte_length, OLD.evidence_reference, OLD.retrieved_at_utc, OLD.created_at_utc) THEN
    RETURN NEW;
  END IF;
  RAISE EXCEPTION 'tenant_raw_retrievals rows are immutable' USING ERRCODE = '55000';
END;
$$;");

            // Serialise with the purge (a FOR UPDATE holder): a retention append or a parse run must take a shared
            // lock on the retrieval row, so it either commits before the purge reads its facts or waits for the
            // purge and then sees the outcome. Without this a hold or a parse run could commit after the gate read.
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION tenant_raw_retrieval_retention_records_guard() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
  prev_version integer;
  prev_until timestamptz;
BEGIN
  PERFORM 1 FROM tenant_raw_retrievals r
  WHERE r.tenant_id = NEW.tenant_id AND r.id = NEW.raw_retrieval_id FOR SHARE;
  IF NOT FOUND THEN
    RAISE EXCEPTION 'a retention record requires a raw retrieval of the same tenant' USING ERRCODE = '23514';
  END IF;
  SELECT e.version, e.retain_until_utc INTO prev_version, prev_until
  FROM tenant_raw_retrieval_retention_records e
  WHERE e.tenant_id = NEW.tenant_id AND e.raw_retrieval_id = NEW.raw_retrieval_id
  ORDER BY e.version DESC LIMIT 1;
  IF NEW.version IS DISTINCT FROM COALESCE(prev_version, 0) + 1 THEN
    RAISE EXCEPTION 'retention record versions must be gapless' USING ERRCODE = '23514';
  END IF;
  IF prev_until IS NOT NULL AND (NEW.retain_until_utc IS NULL OR NEW.retain_until_utc < prev_until) THEN
    RAISE EXCEPTION 'a retention window may only move later' USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END;
$$;");
            migrationBuilder.Sql(@"CREATE FUNCTION tenant_parse_runs_retrieval_not_purged() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
  purged timestamptz;
BEGIN
  SELECT r.purged_at_utc INTO purged FROM tenant_raw_retrievals r
  WHERE r.tenant_id = NEW.tenant_id AND r.id = NEW.raw_retrieval_id FOR SHARE;
  IF purged IS NOT NULL THEN
    RAISE EXCEPTION 'a parse run cannot reference a purged raw retrieval' USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END;
$$;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_parse_runs_retrieval_not_purged
BEFORE INSERT ON tenant_parse_runs
FOR EACH ROW EXECUTE FUNCTION tenant_parse_runs_retrieval_not_purged();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only by design (no down migrations); purged rows cannot be restored.
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_parse_runs_retrieval_not_purged ON tenant_parse_runs;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS tenant_parse_runs_retrieval_not_purged();");
            migrationBuilder.Sql(@"CREATE OR REPLACE FUNCTION tenant_raw_retrievals_immutable() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'tenant_raw_retrievals rows are immutable' USING ERRCODE = '55000';
END;
$$;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_purge_marker_matches_bytes;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals DROP CONSTRAINT ck_tenant_raw_retrievals_byte_length_matches_bytes;");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals ADD CONSTRAINT ck_tenant_raw_retrievals_byte_length_matches_bytes CHECK (byte_length = octet_length(raw_bytes));");
            migrationBuilder.Sql("ALTER TABLE tenant_raw_retrievals ADD CONSTRAINT ck_tenant_raw_retrievals_content_sha256_matches_bytes CHECK (content_sha256 = encode(sha256(raw_bytes), 'hex'));");
            migrationBuilder.DropColumn(name: "purged_at_utc", table: "tenant_raw_retrievals");
            migrationBuilder.AlterColumn<byte[]>(
                name: "raw_bytes", table: "tenant_raw_retrievals", type: "bytea", nullable: false,
                defaultValue: new byte[0], oldClrType: typeof(byte[]), oldType: "bytea", oldNullable: true);
        }
    }
}
