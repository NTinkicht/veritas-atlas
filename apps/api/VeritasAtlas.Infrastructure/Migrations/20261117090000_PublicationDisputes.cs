using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VeritasAtlas.Infrastructure.Persistence;

#nullable disable

namespace VeritasAtlas.Infrastructure.Migrations
{
    // The generated Designer file is omitted to keep the PR reviewable; the model snapshot stays authoritative.
    [DbContext(typeof(VeritasAtlasDbContext))]
    [Migration("20261117090000_PublicationDisputes")]
    public partial class PublicationDisputes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tenant_publication_disputes",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_key = table.Column<Guid>(type: "uuid", nullable: false),
                    decision_version = table.Column<long>(type: "bigint", nullable: false),
                    opened_by_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    opened_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    resolved_by_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    resolution_note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    resolved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_publication_disputes", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_tenant_publication_disputes_tenant_id_not_empty", "tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_tenant_publication_disputes_client_key_not_empty", "client_key <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_tenant_publication_disputes_decision_version_positive", "decision_version > 0");
                    table.CheckConstraint("ck_tenant_publication_disputes_subjects_shape", "length(btrim(opened_by_subject)) > 0 AND opened_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]' AND (resolved_by_subject IS NULL OR (length(btrim(resolved_by_subject)) > 0 AND resolved_by_subject !~ '[\\x01-\\x1f\\x7f-\\x9f]'))");
                    table.CheckConstraint("ck_tenant_publication_disputes_text_shape", "length(btrim(reason)) > 0 AND char_length(reason) <= 2000 AND reason !~ '[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f-\\x9f]' AND (resolution_note IS NULL OR (length(btrim(resolution_note)) > 0 AND char_length(resolution_note) <= 2000 AND resolution_note !~ '[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f-\\x9f]'))");
                    table.CheckConstraint("ck_tenant_publication_disputes_resolution_all_or_none", "(resolved_by_subject IS NULL) = (resolution_note IS NULL) AND (resolved_by_subject IS NULL) = (resolved_at_utc IS NULL) AND (resolved_by_subject IS NULL OR resolved_by_subject <> opened_by_subject)");
                });

            migrationBuilder.CreateIndex(
                name: "ux_tenant_publication_disputes_revision_client_key",
                table: "tenant_publication_disputes",
                columns: new[] { "tenant_id", "revision_id", "client_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenant_publication_disputes_revision_opened",
                table: "tenant_publication_disputes",
                columns: new[] { "tenant_id", "revision_id", "opened_at_utc" });

            // A dispute may only reference a decision (transition) of a revision of the same tenant. After insert
            // the only permitted change is one Open to Resolved update that leaves every other column untouched;
            // delete and truncate are refused (VER-P1-02 slice 4).
            migrationBuilder.Sql(@"CREATE FUNCTION tenant_publication_disputes_guard() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.resolved_at_utc IS NOT NULL THEN
      RAISE EXCEPTION 'publication dispute must be opened unresolved' USING ERRCODE = '23514';
    END IF;
    IF NOT EXISTS (
      SELECT 1 FROM tenant_publication_transitions t
      WHERE t.tenant_id = NEW.tenant_id AND t.revision_id = NEW.revision_id AND t.version = NEW.decision_version) THEN
      RAISE EXCEPTION 'publication dispute requires a same-tenant revision decision' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
  END IF;
  IF TG_OP = 'UPDATE'
     AND OLD.resolved_at_utc IS NULL
     AND NEW.resolved_at_utc IS NOT NULL
     AND NEW.tenant_id = OLD.tenant_id AND NEW.id = OLD.id AND NEW.revision_id = OLD.revision_id
     AND NEW.client_key = OLD.client_key AND NEW.decision_version = OLD.decision_version
     AND NEW.opened_by_subject = OLD.opened_by_subject AND NEW.reason = OLD.reason
     AND NEW.opened_at_utc = OLD.opened_at_utc THEN
    RETURN NEW;
  END IF;
  RAISE EXCEPTION 'tenant_publication_disputes allows only one open-to-resolved update' USING ERRCODE = '55000';
END;
$$;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_disputes_guard
BEFORE INSERT ON tenant_publication_disputes
FOR EACH ROW EXECUTE FUNCTION tenant_publication_disputes_guard();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_disputes_resolve_once
BEFORE UPDATE OR DELETE ON tenant_publication_disputes
FOR EACH ROW EXECUTE FUNCTION tenant_publication_disputes_guard();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_tenant_publication_disputes_no_truncate
BEFORE TRUNCATE ON tenant_publication_disputes
FOR EACH STATEMENT EXECUTE FUNCTION tenant_publication_disputes_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_disputes_no_truncate ON tenant_publication_disputes;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_disputes_resolve_once ON tenant_publication_disputes;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS tr_tenant_publication_disputes_guard ON tenant_publication_disputes;");
            migrationBuilder.DropTable(
                name: "tenant_publication_disputes");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS tenant_publication_disputes_guard();");
        }
    }
}
