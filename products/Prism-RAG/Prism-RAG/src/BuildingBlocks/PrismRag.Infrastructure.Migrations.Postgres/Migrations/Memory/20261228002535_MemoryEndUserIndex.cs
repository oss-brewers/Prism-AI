using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Memory;

/// <inheritdoc />
public partial class MemoryEndUserIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_memory_messages_tenant_id_end_user",
            table: "memory_messages",
            columns: new[] { "tenant_id", "end_user" });

        migrationBuilder.CreateIndex(
            name: "ix_memory_items_tenant_id_end_user",
            table: "memory_items",
            columns: new[] { "tenant_id", "end_user" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_memory_messages_tenant_id_end_user",
            table: "memory_messages");

        migrationBuilder.DropIndex(
            name: "ix_memory_items_tenant_id_end_user",
            table: "memory_items");
    }
}
