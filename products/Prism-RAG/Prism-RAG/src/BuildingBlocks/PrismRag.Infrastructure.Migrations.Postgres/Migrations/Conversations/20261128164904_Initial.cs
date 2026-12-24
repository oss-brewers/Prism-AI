using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Conversations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "assistants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    chat_model = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    generation = table.Column<string>(type: "jsonb", nullable: false),
                    greeting = table.Column<string>(type: "text", nullable: true),
                    dataset_ids = table.Column<string>(type: "jsonb", nullable: false),
                    system_prompt = table.Column<string>(type: "text", nullable: false),
                    variables = table.Column<string>(type: "jsonb", nullable: false),
                    retrieval = table.Column<string>(type: "jsonb", nullable: false),
                    empty_response = table.Column<string>(type: "text", nullable: true),
                    features = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assistants", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assistants_workspace_id_owner_user_id_created_at",
                table: "assistants",
                columns: new[] { "workspace_id", "owner_user_id", "created_at" },
                filter: "deleted_at IS NULL");

            // Every table is owned by a workspace (ADR-022).
            migrationBuilder.EnableWorkspaceRls("assistants");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assistants");
        }
    }
}
