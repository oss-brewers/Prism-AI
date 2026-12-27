using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Access;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_grants_workspace_resource_principal",
            table: "grants");

        migrationBuilder.DropIndex(
            name: "ix_api_keys_workspace_id_user_id",
            table: "api_keys");

        migrationBuilder.MoveToTenant();

        migrationBuilder.CreateIndex(
            name: "ix_grants_workspace_resource_principal",
            table: "grants",
            columns: new[] { "tenant_id", "resource_kind", "resource_id", "principal_kind", "principal_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_tenant_id_user_id",
            table: "api_keys",
            columns: new[] { "tenant_id", "user_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("api_keys", renamed: true);
        migrationBuilder.MoveBackFromTenant("grants", renamed: true);
    }
}
