using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    progress = table.Column<int>(type: "integer", nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    resource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    result = table.Column<string>(type: "jsonb", nullable: true),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "platform_settings",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_platform_settings", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "workspace_settings",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workspace_settings", x => new { x.workspace_id, x.key });
                });

            migrationBuilder.CreateIndex(
                name: "ix_operations_workspace_id_created_at",
                table: "operations",
                columns: new[] { "workspace_id", "created_at" });
            migrationBuilder.EnableWorkspaceRls("workspace_settings");
            migrationBuilder.EnableWorkspaceRls("operations");

            // The audit log (FR-ID-040): partitioned by month, with a partition for any month not made yet, and
            // append-only: the application role may only read and insert, and a trigger refuses every change.
            migrationBuilder.Sql("CREATE SEQUENCE audit_events_sequence;");
            migrationBuilder.Sql("""
                CREATE TABLE audit_events (
                    sequence bigint NOT NULL,
                    at timestamp with time zone NOT NULL,
                    workspace_id uuid NULL,
                    actor uuid NULL,
                    action character varying(100) NOT NULL,
                    outcome character varying(10) NOT NULL,
                    target_kind character varying(50) NULL,
                    target_id character varying(200) NULL,
                    source_ip character varying(64) NULL,
                    details jsonb NOT NULL DEFAULT '{}'::jsonb,
                    prev_hash character varying(64) NOT NULL,
                    hash character varying(64) NOT NULL,
                    CONSTRAINT pk_audit_events PRIMARY KEY (sequence, at)
                ) PARTITION BY RANGE (at);
                """);
            migrationBuilder.CreateMonthlyPartitions("audit_events", 24);
            migrationBuilder.Sql("CREATE TABLE audit_events_default PARTITION OF audit_events DEFAULT;");
            migrationBuilder.Sql("CREATE INDEX ix_audit_events_action_at ON audit_events (action, at);");
            migrationBuilder.Sql("CREATE INDEX ix_audit_events_workspace_id_at ON audit_events (workspace_id, at);");
            migrationBuilder.Sql("""
                CREATE FUNCTION prismrag_audit_append_only() RETURNS trigger LANGUAGE plpgsql AS $audit$
                BEGIN
                    RAISE EXCEPTION 'The audit log is append-only: % is refused.', TG_OP USING ERRCODE = 'insufficient_privilege';
                END
                $audit$;
                """);
            migrationBuilder.Sql("CREATE TRIGGER audit_events_append_only BEFORE UPDATE OR DELETE ON audit_events FOR EACH ROW EXECUTE FUNCTION prismrag_audit_append_only();");
            migrationBuilder.Sql("REVOKE UPDATE, DELETE, TRUNCATE ON TABLE audit_events FROM prismrag_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE audit_events;");
            migrationBuilder.Sql("DROP FUNCTION prismrag_audit_append_only();");
            migrationBuilder.Sql("DROP SEQUENCE audit_events_sequence;");

            migrationBuilder.DropTable(
                name: "operations");

            migrationBuilder.DropTable(
                name: "platform_settings");

            migrationBuilder.DropTable(
                name: "workspace_settings");
        }
    }
}
