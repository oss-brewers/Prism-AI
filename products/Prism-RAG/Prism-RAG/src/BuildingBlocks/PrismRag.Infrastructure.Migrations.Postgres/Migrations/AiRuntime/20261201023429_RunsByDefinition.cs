using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.AiRuntime
{
    /// <inheritdoc />
    public partial class RunsByDefinition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_runs_workspace_id_kind_definition_ref_created_at",
                table: "runs",
                columns: new[] { "workspace_id", "kind", "definition_ref", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_runs_workspace_id_kind_definition_ref_created_at",
                table: "runs");
        }
    }
}
