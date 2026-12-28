using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Connectors;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "data_sources",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                connector_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                settings = table.Column<string>(type: "jsonb", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                auth_method = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                secret_ref = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                account = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                credential_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                oauth_pending = table.Column<string>(type: "jsonb", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_data_sources", x => x.id);
                table.CheckConstraint("ck_data_sources_auth_method", "auth_method IN ('none', 'api_key', 'basic', 'oauth', 'service_account')");
                table.CheckConstraint("ck_data_sources_status", "status IN ('active', 'paused', 'needs_authorization')");
            });

        migrationBuilder.CreateTable(
            name: "data_source_links",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                data_source_id = table.Column<Guid>(type: "uuid", nullable: false),
                dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                scope = table.Column<string>(type: "jsonb", nullable: true),
                schedule = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                prune_schedule = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                auto_parse = table.Column<bool>(type: "boolean", nullable: false),
                allow_large_deletions = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                cursor = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                next_sync_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_prune_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_sync_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_data_source_links", x => x.id);
                table.CheckConstraint("ck_data_source_links_status", "status IN ('active', 'paused', 'awaiting_confirmation')");
                table.ForeignKey(
                    name: "fk_data_source_links_data_sources_data_source_id",
                    column: x => x.data_source_id,
                    principalTable: "data_sources",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "source_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                link_id = table.Column<Guid>(type: "uuid", nullable: false),
                external_id = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                fingerprint = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                last_seen_snapshot = table.Column<Guid>(type: "uuid", nullable: true),
                permissions = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_source_items", x => x.id);
                table.ForeignKey(
                    name: "fk_source_items_data_source_links_link_id",
                    column: x => x.link_id,
                    principalTable: "data_source_links",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "sync_runs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                link_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                job_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                counters = table.Column<string>(type: "jsonb", nullable: false),
                checkpoint = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_runs", x => x.id);
                table.CheckConstraint("ck_sync_runs_kind", "kind IN ('sync', 'prune', 'rebuild', 'permissions')");
                table.CheckConstraint("ck_sync_runs_status", "status IN ('running', 'succeeded', 'failed', 'throttled', 'awaiting_confirmation')");
                table.ForeignKey(
                    name: "fk_sync_runs_data_source_links_link_id",
                    column: x => x.link_id,
                    principalTable: "data_source_links",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_data_source_links_data_source_id",
            table: "data_source_links",
            column: "data_source_id");

        migrationBuilder.CreateIndex(
            name: "ix_data_source_links_next_sync_at",
            table: "data_source_links",
            column: "next_sync_at");

        migrationBuilder.CreateIndex(
            name: "ix_data_source_links_tenant_id_dataset_id",
            table: "data_source_links",
            columns: new[] { "tenant_id", "dataset_id" });

        migrationBuilder.CreateIndex(
            name: "ux_data_sources_name",
            table: "data_sources",
            columns: new[] { "tenant_id", "name_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_source_items_document_id",
            table: "source_items",
            column: "document_id");

        migrationBuilder.CreateIndex(
            name: "ix_source_items_link_id_external_id",
            table: "source_items",
            columns: new[] { "link_id", "external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_sync_runs_link_id_started_at",
            table: "sync_runs",
            columns: new[] { "link_id", "started_at" });

        migrationBuilder.CreateIndex(
            name: "ix_sync_runs_one_running_per_link",
            table: "sync_runs",
            column: "link_id",
            unique: true,
            filter: "status = 'running'");

        migrationBuilder.EnableTenantIsolation(
            "data_sources",
            "data_source_links",
            "sync_runs",
            "source_items");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "source_items");

        migrationBuilder.DropTable(
            name: "sync_runs");

        migrationBuilder.DropTable(
            name: "data_source_links");

        migrationBuilder.DropTable(
            name: "data_sources");
    }
}
