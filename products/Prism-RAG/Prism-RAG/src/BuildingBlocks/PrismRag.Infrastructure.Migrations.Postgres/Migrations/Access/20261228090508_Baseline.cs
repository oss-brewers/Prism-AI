using System;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Migrations.Postgres;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Access;

/// <inheritdoc />
public partial class Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "api_keys",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_by = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                prefix = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                scopes = table.Column<string[]>(type: "text[]", nullable: false),
                resource_scope = table.Column<string[]>(type: "text[]", nullable: true),
                role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_api_keys", x => x.id);
                table.CheckConstraint("ck_api_keys_role", "role IN ('viewer', 'editor', 'admin', 'owner')");
            });

        migrationBuilder.CreateTable(
            name: "grants",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                resource_kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                resource_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                principal_kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                principal_id = table.Column<string>(type: "text", nullable: false),
                role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                granted_by = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_grants", x => x.id);
                table.CheckConstraint("ck_grants_role", "role IN ('viewer', 'editor', 'admin', 'owner')");
            });

        migrationBuilder.CreateTable(
            name: "host_data_protection_keys",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                friendly_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                xml = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_host_data_protection_keys", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_created_by",
            table: "api_keys",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_prefix",
            table: "api_keys",
            column: "prefix",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_api_keys_tenant_id_created_by",
            table: "api_keys",
            columns: new[] { "tenant_id", "created_by" });

        migrationBuilder.CreateIndex(
            name: "ix_grants_principal_kind_principal_id",
            table: "grants",
            columns: new[] { "principal_kind", "principal_id" });

        migrationBuilder.CreateIndex(
            name: "ix_grants_workspace_resource_principal",
            table: "grants",
            columns: new[] { "tenant_id", "resource_kind", "resource_id", "principal_kind", "principal_id" },
            unique: true);

        migrationBuilder.EnableTenantIsolation(
            "grants");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "api_keys");

        migrationBuilder.DropTable(
            name: "grants");

        migrationBuilder.DropTable(
            name: "host_data_protection_keys");
    }
}
