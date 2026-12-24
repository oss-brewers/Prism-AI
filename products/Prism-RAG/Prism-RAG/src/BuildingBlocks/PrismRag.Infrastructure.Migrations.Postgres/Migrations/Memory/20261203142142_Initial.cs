using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Memory
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "memories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sharing_scope = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    embedding_model = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    embedding_dimensions = table.Column<int>(type: "integer", nullable: false),
                    chat_model = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    types = table.Column<string[]>(type: "text[]", nullable: false),
                    size_limit_bytes = table.Column<long>(type: "bigint", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    forgetting_policy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    extraction = table.Column<string>(type: "jsonb", nullable: false),
                    isolation = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    last_seq = table.Column<long>(type: "bigint", nullable: false),
                    locked = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_memories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "memory_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    memory_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    source_message_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    end_user = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    agent_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    session_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    valid_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    valid_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    forgotten_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    indexed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    size_bytes = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_memory_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_memory_items_memories_memory_id",
                        column: x => x.memory_id,
                        principalTable: "memories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "memory_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    memory_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    agent_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    session_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    end_user = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content = table.Column<string>(type: "character varying(65536)", maxLength: 65536, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    extracted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    indexed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    size_bytes = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_memory_messages", x => x.id);
                    table.ForeignKey(
                        name: "fk_memory_messages_memories_memory_id",
                        column: x => x.memory_id,
                        principalTable: "memories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_memories_workspace_id_name",
                table: "memories",
                columns: new[] { "workspace_id", "name" });

            migrationBuilder.CreateIndex(
                name: "ix_memory_items_memory_id_type_created_at",
                table: "memory_items",
                columns: new[] { "memory_id", "type", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_memory_messages_memory_id_extracted_at",
                table: "memory_messages",
                columns: new[] { "memory_id", "extracted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_memory_messages_memory_id_seq",
                table: "memory_messages",
                columns: new[] { "memory_id", "seq" },
                unique: true);

            // Every memory table is a workspace's (ADR-022).
            foreach (var table in new[] { "memories", "memory_messages", "memory_items" })
            {
                migrationBuilder.EnableWorkspaceRls(table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "memory_items");

            migrationBuilder.DropTable(
                name: "memory_messages");

            migrationBuilder.DropTable(
                name: "memories");
        }
    }
}
