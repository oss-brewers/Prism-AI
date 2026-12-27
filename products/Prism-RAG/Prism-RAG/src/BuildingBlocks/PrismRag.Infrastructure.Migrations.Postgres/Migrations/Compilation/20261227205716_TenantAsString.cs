using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Compilation;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_compilation_template_groups_workspace_id_name",
            table: "compilation_template_groups");

        migrationBuilder.DropPrimaryKey(
            name: "pk_compilation_cache",
            table: "compilation_cache");

        migrationBuilder.MoveToTenant();

        migrationBuilder.AddPrimaryKey(
            name: "pk_compilation_cache",
            table: "compilation_cache",
            columns: new[] { "tenant_id", "key" });

        migrationBuilder.CreateIndex(
            name: "ix_compilation_template_groups_tenant_id_name",
            table: "compilation_template_groups",
            columns: new[] { "tenant_id", "name" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("artifacts", renamed: true);
        migrationBuilder.MoveBackFromTenant("artifact_edges", renamed: true);
        migrationBuilder.MoveBackFromTenant("compilation_cache", renamed: true);
        migrationBuilder.MoveBackFromTenant("compile_backlog", renamed: true);
        migrationBuilder.MoveBackFromTenant("compile_runs", renamed: true);
        migrationBuilder.MoveBackFromTenant("compilation_templates", renamed: true);
        migrationBuilder.MoveBackFromTenant("compilation_template_groups", renamed: true);
    }
}
