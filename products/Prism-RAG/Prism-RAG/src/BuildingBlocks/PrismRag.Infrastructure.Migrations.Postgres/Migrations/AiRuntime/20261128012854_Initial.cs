using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.AiRuntime
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The events of the built-in host's runs (design document 02, section 4.7): append-only and partitioned by
            // month, with a partition for any month not made yet, so that old months can be dropped. The key has the
            // partition key in it; the sequence is unique per run because the host appends under a lock on the run.
            migrationBuilder.Sql("""
                CREATE TABLE run_events (
                    run_id uuid NOT NULL,
                    seq bigint NOT NULL,
                    at timestamp with time zone NOT NULL,
                    workspace_id uuid NOT NULL,
                    type character varying(50) NOT NULL,
                    executor_id character varying(300) NULL,
                    data jsonb NOT NULL,
                    CONSTRAINT pk_run_events PRIMARY KEY (run_id, seq, at)
                ) PARTITION BY RANGE (at);
                """);
            migrationBuilder.CreateMonthlyPartitions("run_events", 24);
            migrationBuilder.Sql("CREATE TABLE run_events_default PARTITION OF run_events DEFAULT;");
            migrationBuilder.CreateTable(
                name: "runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    definition_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    definition_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parent_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    inputs = table.Column<string>(type: "jsonb", nullable: false),
                    outputs = table.Column<string>(type: "jsonb", nullable: true),
                    usage = table.Column<string>(type: "jsonb", nullable: true),
                    error = table.Column<string>(type: "jsonb", nullable: true),
                    step_count = table.Column<int>(type: "integer", nullable: false),
                    lease_owner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    host_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    cancel_requested = table.Column<bool>(type: "boolean", nullable: false),
                    trigger = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "workflow_checkpoints",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checkpoint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_checkpoint_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    envelope = table.Column<string>(type: "jsonb", nullable: false),
                    payload = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_checkpoints", x => new { x.run_id, x.checkpoint_id });
                });

            migrationBuilder.CreateTable(
                name: "pending_requests",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    port_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    answer = table.Column<string>(type: "jsonb", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pending_requests", x => new { x.run_id, x.request_id });
                    table.ForeignKey(
                        name: "fk_pending_requests_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_runs_parent_run_id",
                table: "runs",
                column: "parent_run_id",
                filter: "parent_run_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_runs_recoverable",
                table: "runs",
                columns: new[] { "host_state", "lease_until" },
                filter: "host_state IN ('pending', 'running')");

            migrationBuilder.CreateIndex(
                name: "ix_runs_workspace_id_created_at",
                table: "runs",
                columns: new[] { "workspace_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_workflow_checkpoints_run_id_position",
                table: "workflow_checkpoints",
                columns: new[] { "run_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_workflow_checkpoints_workspace_id_run_id_created_at",
                table: "workflow_checkpoints",
                columns: new[] { "workspace_id", "run_id", "created_at" },
                descending: new[] { false, false, true });

            // Every table is owned by a workspace (ADR-022).
            migrationBuilder.EnableWorkspaceRls("runs");
            migrationBuilder.EnableWorkspaceRls("run_events");
            migrationBuilder.EnableWorkspaceRls("pending_requests");
            migrationBuilder.EnableWorkspaceRls("workflow_checkpoints");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_requests");

            migrationBuilder.DropTable(
                name: "run_events");

            migrationBuilder.DropTable(
                name: "workflow_checkpoints");

            migrationBuilder.DropTable(
                name: "runs");
        }
    }
}
