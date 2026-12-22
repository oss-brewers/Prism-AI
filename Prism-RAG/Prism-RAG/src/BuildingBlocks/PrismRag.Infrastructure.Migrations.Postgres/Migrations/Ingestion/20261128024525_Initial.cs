using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Ingestion
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "ingestion_messages_sequence");

            migrationBuilder.CreateSequence(
                name: "ingestion_progress_sequence");

            // The user-visible log of the runs (FR-DS-014): append-only and partitioned by month, with a partition for any
            // month not made yet, so that old months can be dropped. The key has the partition key in it.
            migrationBuilder.Sql("""
                CREATE TABLE ingestion_messages (
                    run_id uuid NOT NULL,
                    sequence bigint NOT NULL DEFAULT nextval('ingestion_messages_sequence'),
                    at timestamp with time zone NOT NULL,
                    workspace_id uuid NOT NULL,
                    level character varying(10) NOT NULL,
                    stage character varying(50) NULL,
                    text character varying(2000) NOT NULL,
                    CONSTRAINT pk_ingestion_messages PRIMARY KEY (run_id, sequence, at)
                ) PARTITION BY RANGE (at);
                """);
            migrationBuilder.CreateMonthlyPartitions("ingestion_messages", 24);
            migrationBuilder.Sql("CREATE TABLE ingestion_messages_default PARTITION OF ingestion_messages DEFAULT;");
            migrationBuilder.Sql("CREATE INDEX ix_ingestion_messages_workspace_id_at ON ingestion_messages (workspace_id, at);");
            migrationBuilder.CreateTable(
                name: "ingestion_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    pipeline_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    config_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_generation = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    stage = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    progress = table.Column<int>(type: "integer", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    cancel_requested = table.Column<bool>(type: "boolean", nullable: false),
                    workflow_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    counters = table.Column<string>(type: "jsonb", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ingestion_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ingestion_stage_runs",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    duration_ms = table.Column<long>(type: "bigint", nullable: true),
                    counters = table.Column<string>(type: "jsonb", nullable: false),
                    result_blob = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    warnings = table.Column<string>(type: "jsonb", nullable: false),
                    error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ingestion_stage_runs", x => new { x.run_id, x.position });
                    table.ForeignKey(
                        name: "fk_ingestion_stage_runs_ingestion_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "ingestion_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ingestion_runs_active_document",
                table: "ingestion_runs",
                column: "document_id",
                unique: true,
                filter: "status IN ('queued', 'running')");

            migrationBuilder.CreateIndex(
                name: "ix_ingestion_runs_dataset_id_version",
                table: "ingestion_runs",
                columns: new[] { "dataset_id", "version" });

            migrationBuilder.CreateIndex(
                name: "ix_ingestion_runs_workspace_id_dataset_id_created_at",
                table: "ingestion_runs",
                columns: new[] { "workspace_id", "dataset_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ingestion_runs_workspace_id_status",
                table: "ingestion_runs",
                columns: new[] { "workspace_id", "status" });

            // Every table is owned by a workspace (ADR-022).
            migrationBuilder.EnableWorkspaceRls("ingestion_runs");
            migrationBuilder.EnableWorkspaceRls("ingestion_stage_runs");
            migrationBuilder.EnableWorkspaceRls("ingestion_messages");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ingestion_messages");

            migrationBuilder.DropTable(
                name: "ingestion_stage_runs");

            migrationBuilder.DropTable(
                name: "ingestion_runs");

            migrationBuilder.DropSequence(
                name: "ingestion_messages_sequence");

            migrationBuilder.DropSequence(
                name: "ingestion_progress_sequence");
        }
    }
}
