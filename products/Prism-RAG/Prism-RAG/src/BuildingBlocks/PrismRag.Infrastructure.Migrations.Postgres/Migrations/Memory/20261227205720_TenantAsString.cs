using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Memory;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_memories_workspace_id_name",
            table: "memories");

        migrationBuilder.MoveToTenant();

        migrationBuilder.CreateIndex(
            name: "ix_memories_tenant_id_name",
            table: "memories",
            columns: new[] { "tenant_id", "name" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("memories", renamed: true);
        migrationBuilder.MoveBackFromTenant("memory_items", renamed: true);
        migrationBuilder.MoveBackFromTenant("memory_messages", renamed: true);
    }
}
