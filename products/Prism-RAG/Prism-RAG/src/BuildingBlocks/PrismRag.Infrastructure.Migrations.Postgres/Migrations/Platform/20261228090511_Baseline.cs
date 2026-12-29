using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "host_heartbeats",
            columns: table => new
            {
                host_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                roles = table.Column<List<string>>(type: "text[]", nullable: false),
                version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                stats = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_host_heartbeats", x => x.host_id);
            });

        migrationBuilder.CreateTable(
            name: "operations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                progress = table.Column<int>(type: "integer", nullable: false),
                message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                resource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                result = table.Column<string>(type: "jsonb", nullable: true),
                error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_by = table.Column<string>(type: "text", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_operations", x => x.id);
                table.CheckConstraint("ck_operations_status", "status IN ('running', 'succeeded', 'failed')");
            });

        migrationBuilder.CreateTable(
            name: "platform_settings",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                value = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_settings", x => x.key);
            });

        migrationBuilder.CreateTable(
            name: "quota_usage",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                used = table.Column<long>(type: "bigint", nullable: false),
                warned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quota_usage", x => new { x.tenant_id, x.kind, x.period_start });
                table.CheckConstraint("ck_quota_usage_kind", "kind IN ('storage', 'documents', 'chunks', 'datasets', 'memories', 'concurrent_ingestion')");
            });

        migrationBuilder.CreateTable(
            name: "quotas",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                soft_limit = table.Column<long>(type: "bigint", nullable: true),
                hard_limit = table.Column<long>(type: "bigint", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_quotas", x => new { x.tenant_id, x.kind });
                table.CheckConstraint("ck_quotas_kind", "kind IN ('storage', 'documents', 'chunks', 'datasets', 'memories', 'concurrent_ingestion')");
            });

        migrationBuilder.CreateTable(
            name: "tenant_settings",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                value = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tenant_settings", x => new { x.tenant_id, x.key });
            });

        migrationBuilder.CreateTable(
            name: "tenants",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                state = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                own_domains = table.Column<string[]>(type: "text[]", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tenants", x => x.tenant_id);
            });

        migrationBuilder.CreateTable(
            name: "webhook_subscriptions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                events = table.Column<List<string>>(type: "text[]", nullable: false),
                secret_ref = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_webhook_subscriptions", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "webhook_deliveries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                body = table.Column<string>(type: "jsonb", nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                last_status_code = table.Column<int>(type: "integer", nullable: true),
                last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                retry_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_webhook_deliveries", x => x.id);
                table.ForeignKey(
                    name: "fk_webhook_deliveries_webhook_subscriptions_subscription_id",
                    column: x => x.subscription_id,
                    principalTable: "webhook_subscriptions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_host_heartbeats_last_seen_at",
            table: "host_heartbeats",
            column: "last_seen_at");

        migrationBuilder.CreateIndex(
            name: "ix_operations_tenant_id_created_at",
            table: "operations",
            columns: new[] { "tenant_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_webhook_deliveries_subscription_id_created_at",
            table: "webhook_deliveries",
            columns: new[] { "subscription_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_webhook_subscriptions_tenant_id",
            table: "webhook_subscriptions",
            column: "tenant_id");

        migrationBuilder.EnableTenantIsolation(
            "operations",
            "tenant_settings",
            "webhook_subscriptions",
            "webhook_deliveries",
            "quotas",
            "quota_usage");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "host_heartbeats");

        migrationBuilder.DropTable(
            name: "operations");

        migrationBuilder.DropTable(
            name: "platform_settings");

        migrationBuilder.DropTable(
            name: "quota_usage");

        migrationBuilder.DropTable(
            name: "quotas");

        migrationBuilder.DropTable(
            name: "tenant_settings");

        migrationBuilder.DropTable(
            name: "tenants");

        migrationBuilder.DropTable(
            name: "webhook_deliveries");

        migrationBuilder.DropTable(
            name: "webhook_subscriptions");
    }
}
