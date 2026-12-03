using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Conversations
{
    /// <inheritdoc />
    public partial class AssistantAgentic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "agentic",
                table: "assistants",
                type: "jsonb",
                nullable: false,
                defaultValue: "{\"effort\":\"medium\"}");

            migrationBuilder.AddColumn<string>(
                name: "agentic_template",
                table: "assistants",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "agentic",
                table: "assistants");

            migrationBuilder.DropColumn(
                name: "agentic_template",
                table: "assistants");
        }
    }
}
