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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only by design (no down migrations); purged rows cannot be restored.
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
