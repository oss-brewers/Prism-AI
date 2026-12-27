using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Retrieval;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_saved_queries_workspace_id_dataset_id",
            table: "saved_queries");

        migrationBuilder.DropIndex(
            name: "ix_evaluation_sets_workspace_id_dataset_id",
            table: "evaluation_sets");

        migrationBuilder.MoveToTenant();

        migrationBuilder.CreateIndex(
            name: "ix_saved_queries_tenant_id_dataset_id",
            table: "saved_queries",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.CreateIndex(
            name: "ix_evaluation_sets_tenant_id_dataset_id",
            table: "evaluation_sets",
            columns: new[] { "tenant_id", "dataset_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("evaluation_runs", renamed: true);
        migrationBuilder.MoveBackFromTenant("evaluation_sets", renamed: true);
        migrationBuilder.MoveBackFromTenant("saved_queries", renamed: true);
    }
}
