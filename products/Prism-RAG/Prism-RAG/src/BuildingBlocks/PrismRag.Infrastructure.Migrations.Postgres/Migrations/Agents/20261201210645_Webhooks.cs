using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Agents
{
    /// <inheritdoc />
    public partial class Webhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "expose_inputs",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_public",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "agent_webhooks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    path_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    methods = table.Column<string>(type: "jsonb", nullable: false),
                    security = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    header = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    username = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    tolerance_seconds = table.Column<int>(type: "integer", nullable: false),
                    issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    audience = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    secret_ref = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ip_allow_list = table.Column<string>(type: "jsonb", nullable: false),
                    schema = table.Column<string>(type: "jsonb", nullable: true),
                    response_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    body_limit_bytes = table.Column<int>(type: "integer", nullable: false),
                    final_timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rotated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_webhooks", x => x.id);
                    table.ForeignKey(
                        name: "fk_agent_webhooks_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // The calls of webhooks (FR-AGT-051): partitioned by month, three months of partitions made now and a default one
            // for any month not made yet; the scheduler role keeps them, and drops the months beyond the retention.
            migrationBuilder.Sql("CREATE SEQUENCE webhook_calls_sequence;");
            migrationBuilder.Sql("""
                CREATE TABLE webhook_calls (
                    id bigint NOT NULL DEFAULT nextval('webhook_calls_sequence'),
                    at timestamp with time zone NOT NULL,
                    workspace_id uuid NOT NULL,
                    webhook_id uuid NOT NULL,
                    method character varying(10) NOT NULL,
                    source character varying(64) NOT NULL,
                    status integer NOT NULL,
                    outcome character varying(20) NOT NULL,
                    run_id uuid NULL,
                    latency_ms bigint NOT NULL,
                    CONSTRAINT pk_webhook_calls PRIMARY KEY (id, at)
                ) PARTITION BY RANGE (at);
                """);
            migrationBuilder.CreateMonthlyPartitions("webhook_calls", 3);
            migrationBuilder.Sql("CREATE TABLE webhook_calls_default PARTITION OF webhook_calls DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ix_agent_webhooks_agent_id_path_token",
                table: "agent_webhooks",
                columns: new[] { "agent_id", "path_token" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_calls_webhook_id_at",
                table: "webhook_calls",
                columns: new[] { "webhook_id", "at" });

            migrationBuilder.EnableWorkspaceRls("agent_webhooks");
            migrationBuilder.EnableWorkspaceRls("webhook_calls");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_webhooks");

            migrationBuilder.DropTable(
                name: "webhook_calls");

            migrationBuilder.Sql("DROP SEQUENCE IF EXISTS webhook_calls_sequence;");

            migrationBuilder.DropColumn(
                name: "expose_inputs",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "is_public",
                table: "agents");
        }
    }
}
