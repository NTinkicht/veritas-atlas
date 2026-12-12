using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VeritasAtlas.Infrastructure.Persistence;

#nullable disable

namespace VeritasAtlas.Infrastructure.Migrations
{
    // The generated Designer file is omitted to keep the PR reviewable; the model snapshot stays authoritative.
    [DbContext(typeof(VeritasAtlasDbContext))]
    [Migration("20261118090000_PublicationRevisionEvidence")]
    public partial class PublicationRevisionEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tenant_publication_revision_evidence",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    evidence_ref = table.Column<string>(type: "character varying(68)", maxLength: 68, nullable: false),
                    freshness_required = table.Column<bool>(type: "boolean", nullable: false),
                    historical_evidence_allowed = table.Column<bool>(type: "boolean", nullable: false),
                    historical_time_context_preserved = table.Column<bool>(type: "boolean", nullable: false),
                    added_by_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_publication_revision_evidence", x => new { x.tenant_id, x.revision_id, x.evidence_ref });
                    table.CheckConstraint("ck_tenant_publication_revision_evidence_tenant_id_not_empty", "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_tenant_publication_revision_evidence_ref_shape", "evidence_ref ~ '^ev1:[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_tenant_publication_revision_evidence_subject_shape", "length(btrim(added_by_subject)) > 0 AND added_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'");
                    table.CheckConstraint("ck_tenant_publication_revision_evidence_policy_shape", "historical_evidence_allowed OR NOT historical_time_context_preserved");
                    table.ForeignKey(
                        name: "fk_tenant_publication_revision_evidence_revision",
                        columns: x => new { x.tenant_id, x.revision_id },
                        principalTable: "tenant_publication_revisions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            // A reference may only be bound to a Draft revision (same tenant by the composite FK) and only if it is a verified
            // evidence reference of that same tenant. The share lock on the revision row keeps a concurrent Submit from
            // slipping between the state check and the insert. After insert no update, delete or truncate is allowed.
            migrationBuilder.Sql(@"CREATE FUNCTION tenant_publication_revision_evidence_guard() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
  rev_state text;
BEGIN
  IF TG_OP = 'INSERT' THEN
    SELECT r.state INTO rev_state FROM tenant_publication_revisions r
    WHERE r.tenant_id = NEW.tenant_id AND r.id = NEW.revision_id FOR SHARE;
    IF rev_state IS DISTINCT FROM 'Draft' THEN
      RAISE EXCEPTION 'publication evidence may only be bound to a draft revision' USING ERRCODE = '23514';
    END IF;
    IF NOT EXISTS (
      SELECT 1 FROM tenant_evidence_verifications v
      WHERE v.tenant_id = NEW.tenant_id AND v.parent_evidence_ref = NEW.evidence_ref) THEN
      RAISE EXCEPTION 'publication evidence requires a verified same-tenant evidence reference' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
  END IF;
  RAISE EXCEPTION 'tenant_publication_revision_evidence is append-only' USING ERRCODE = '55000';
END;
$$;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_revision_evidence_insert
BEFORE INSERT ON tenant_publication_revision_evidence
FOR EACH ROW EXECUTE FUNCTION tenant_publication_revision_evidence_guard();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_revision_evidence_append_only
BEFORE UPDATE OR DELETE ON tenant_publication_revision_evidence
FOR EACH ROW EXECUTE FUNCTION tenant_publication_revision_evidence_guard();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_revision_evidence_no_truncate
BEFORE TRUNCATE ON tenant_publication_revision_evidence
FOR EACH STATEMENT EXECUTE FUNCTION tenant_publication_revision_evidence_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_revision_evidence_no_truncate ON tenant_publication_revision_evidence;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_revision_evidence_append_only ON tenant_publication_revision_evidence;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_revision_evidence_insert ON tenant_publication_revision_evidence;");
            migrationBuilder.DropTable(
                name: "tenant_publication_revision_evidence");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS tenant_publication_revision_evidence_guard();");
        }
    }
}
