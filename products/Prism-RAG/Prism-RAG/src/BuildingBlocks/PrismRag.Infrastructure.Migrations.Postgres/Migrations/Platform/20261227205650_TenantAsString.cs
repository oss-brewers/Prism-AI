using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform;

/// <inheritdoc />
public partial class TenantAsString : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // C6.1: every tenant column moves to text in place, its data and policy kept, rather than dropped and added.
        migrationBuilder.DropIndex(
            name: "ix_webhook_subscriptions_workspace_id",
            table: "webhook_subscriptions");

        migrationBuilder.DropPrimaryKey(
            name: "pk_tenant_settings",
            table: "tenant_settings");

        migrationBuilder.DropPrimaryKey(
            name: "pk_quotas",
            table: "quotas");

        migrationBuilder.DropPrimaryKey(
            name: "pk_quota_usage",
            table: "quota_usage");

        migrationBuilder.DropIndex(
            name: "ix_operations_workspace_id_created_at",
            table: "operations");

        migrationBuilder.MoveToTenant();

        migrationBuilder.AddPrimaryKey(
            name: "pk_tenant_settings",
            table: "tenant_settings",
            columns: new[] { "tenant_id", "key" });

        migrationBuilder.AddPrimaryKey(
            name: "pk_quotas",
            table: "quotas",
            columns: new[] { "tenant_id", "kind" });

        migrationBuilder.AddPrimaryKey(
            name: "pk_quota_usage",
            table: "quota_usage",
            columns: new[] { "tenant_id", "kind", "period_start" });

        migrationBuilder.CreateIndex(
            name: "ix_webhook_subscriptions_tenant_id",
            table: "webhook_subscriptions",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_operations_tenant_id_created_at",
            table: "operations",
            columns: new[] { "tenant_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Back to the workspace's uuid; a tenant that is not a Guid's text fails the cast, as it must.
        migrationBuilder.MoveBackFromTenant("operations", renamed: true);
        migrationBuilder.MoveBackFromTenant("quota_usage", renamed: true);
        migrationBuilder.MoveBackFromTenant("quotas", renamed: true);
        migrationBuilder.MoveBackFromTenant("webhook_deliveries", renamed: true);
        migrationBuilder.MoveBackFromTenant("webhook_subscriptions", renamed: true);
        migrationBuilder.MoveBackFromTenant("tenant_settings", renamed: true);
        migrationBuilder.MoveBackFromTenant("tenants", renamed: false);
    }
}
