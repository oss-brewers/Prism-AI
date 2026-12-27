using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Platform.Infrastructure;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Platform
{
    /// <summary>
    /// The Platform module reduced (C3.5): the hash-chained audit log and its table go, as audit records now travel through
    /// the outbox to the audit sink; <c>workspace_settings</c> becomes <c>tenant_settings</c>; and a small <c>tenants</c>
    /// table holds what an operator says of a tenant: its name and its state (L02, section 8).
    /// </summary>
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261227130000_TenantsAndAuditOutbox")]
    public partial class TenantsAndAuditOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS audit_events CASCADE;
                DROP SEQUENCE IF EXISTS audit_events_sequence;
                DROP FUNCTION IF EXISTS prismrag_audit_append_only() CASCADE;
                ALTER TABLE workspace_settings RENAME TO tenant_settings;
                ALTER TABLE tenant_settings RENAME CONSTRAINT pk_workspace_settings TO pk_tenant_settings;
                CREATE TABLE tenants (
                    tenant_id uuid NOT NULL,
                    display_name character varying(200),
                    state character varying(10) NOT NULL,
                    own_domains text[] NOT NULL,
                    created_at timestamp with time zone NOT NULL,
                    updated_at timestamp with time zone NOT NULL,
                    CONSTRAINT pk_tenants PRIMARY KEY (tenant_id));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE tenants;
                ALTER TABLE tenant_settings RENAME CONSTRAINT pk_tenant_settings TO pk_workspace_settings;
                ALTER TABLE tenant_settings RENAME TO workspace_settings;
                """);
        }
    }
}
