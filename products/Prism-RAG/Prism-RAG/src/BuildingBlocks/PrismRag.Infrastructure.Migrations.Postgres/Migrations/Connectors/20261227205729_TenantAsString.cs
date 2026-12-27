using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Connectors;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_data_sources_workspace_id_name",
            table: "data_sources");

        migrationBuilder.DropIndex(
            name: "ix_data_source_links_workspace_id_dataset_id",
            table: "data_source_links");

        migrationBuilder.MoveToTenant();

        migrationBuilder.CreateIndex(
            name: "ix_data_sources_tenant_id_name",
            table: "data_sources",
            columns: new[] { "tenant_id", "name" });

        migrationBuilder.CreateIndex(
            name: "ix_data_source_links_tenant_id_dataset_id",
            table: "data_source_links",
            columns: new[] { "tenant_id", "dataset_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("data_sources", renamed: true);
        migrationBuilder.MoveBackFromTenant("data_source_links", renamed: true);
        migrationBuilder.MoveBackFromTenant("source_items", renamed: true);
        migrationBuilder.MoveBackFromTenant("sync_runs", renamed: true);
    }
}
