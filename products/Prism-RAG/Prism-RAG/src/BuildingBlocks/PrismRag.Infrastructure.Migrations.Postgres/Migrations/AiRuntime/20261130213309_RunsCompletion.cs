using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.AiRuntime
{
    /// <inheritdoc />
    public partial class RunsCompletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "depth",
                table: "runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "suspended_at",
                table: "runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "run_effects",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effect_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_run_effects", x => new { x.run_id, x.effect_key });
                    table.ForeignKey(
                        name: "fk_run_effects_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.EnableWorkspaceRls("run_effects");

            migrationBuilder.CreateIndex(
                name: "ix_runs_suspended",
                table: "runs",
                column: "suspended_at",
                filter: "status = 'suspended'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "run_effects");

            migrationBuilder.DropIndex(
                name: "ix_runs_suspended",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "depth",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "suspended_at",
                table: "runs");
        }
    }
}
