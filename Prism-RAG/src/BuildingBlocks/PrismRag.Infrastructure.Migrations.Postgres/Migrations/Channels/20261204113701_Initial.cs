using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Channels
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channels",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plugin_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    target_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    target_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    settings = table.Column<JsonElement>(type: "jsonb", nullable: false),
                    secret_ref = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    group_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    runtime = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channels", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "channel_conversations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_message_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_conversations", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_conversations_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_conversations_channel_id_conversation_key",
                table: "channel_conversations",
                columns: new[] { "channel_id", "conversation_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channels_enabled",
                table: "channels",
                column: "enabled");

            migrationBuilder.CreateIndex(
                name: "ix_channels_workspace_id_name",
                table: "channels",
                columns: new[] { "workspace_id", "name" },
                unique: true);

            // Every channel table is a workspace's (ADR-022).
            foreach (var table in new[] { "channels", "channel_conversations" })
            {
                migrationBuilder.EnableWorkspaceRls(table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_conversations");

            migrationBuilder.DropTable(
                name: "channels");
        }
    }
}
