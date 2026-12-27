using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Access.Infrastructure;
using PrismRag.Infrastructure.Persistence;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Access
{
    /// <summary>
    /// The Access module takes over from the platform's identity (work package C3.4). On a database the Identity module
    /// migrated, its grants become <c>grants</c>, cut to the kinds that still take grants; its API keys keep their rows with
    /// the role their owner held, and lose their foreign keys to users and workspaces; its key ring stays; and its other
    /// tables go, with its migration history. On a new database the three tables are made.
    /// </summary>
    [DbContext(typeof(AccessDbContext))]
    [Migration("20261227120000_AccessTakesOver")]
    public partial class AccessTakesOver : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $access$
                BEGIN
                    IF to_regclass('public.resource_grants') IS NOT NULL AND to_regclass('public.grants') IS NULL THEN
                        ALTER TABLE resource_grants DROP CONSTRAINT IF EXISTS fk_resource_grants_workspaces_workspace_id;
                        DELETE FROM resource_grants WHERE resource_kind NOT IN ('dataset', 'memory');
                        ALTER TABLE resource_grants RENAME TO grants;
                        ALTER TABLE grants RENAME CONSTRAINT pk_resource_grants TO pk_grants;
                        ALTER INDEX ix_resource_grants_principal_kind_principal_id RENAME TO ix_grants_principal_kind_principal_id;
                        ALTER INDEX ix_resource_grants_workspace_id_resource_kind_resource_id_prin RENAME TO ix_grants_workspace_resource_principal;
                    END IF;

                    IF to_regclass('public.api_keys') IS NOT NULL AND NOT EXISTS (
                        SELECT FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'api_keys' AND column_name = 'role') THEN
                        ALTER TABLE api_keys DROP CONSTRAINT IF EXISTS fk_api_keys_users_user_id;
                        ALTER TABLE api_keys DROP CONSTRAINT IF EXISTS fk_api_keys_workspaces_workspace_id;
                        ALTER TABLE api_keys ADD COLUMN role character varying(10);
                        IF to_regclass('public.workspace_members') IS NOT NULL THEN
                            UPDATE api_keys SET role = members.role
                            FROM workspace_members members
                            WHERE members.user_id = api_keys.user_id AND members.workspace_id = api_keys.workspace_id;
                        END IF;

                        -- A key whose owner had left its workspace acted with nothing; it is revoked, with the least role.
                        UPDATE api_keys SET role = 'viewer', revoked_at = COALESCE(revoked_at, now()) WHERE role IS NULL;
                        ALTER TABLE api_keys ALTER COLUMN role SET NOT NULL;
                    END IF;
                END $access$;

                CREATE TABLE IF NOT EXISTS grants (
                    id uuid NOT NULL,
                    workspace_id uuid NOT NULL,
                    resource_kind character varying(30) NOT NULL,
                    resource_id character varying(100) NOT NULL,
                    principal_kind character varying(10) NOT NULL,
                    principal_id uuid NOT NULL,
                    role character varying(10) NOT NULL,
                    granted_by uuid NOT NULL,
                    created_at timestamp with time zone NOT NULL,
                    updated_at timestamp with time zone NOT NULL,
                    CONSTRAINT pk_grants PRIMARY KEY (id));
                CREATE INDEX IF NOT EXISTS ix_grants_principal_kind_principal_id ON grants (principal_kind, principal_id);
                CREATE UNIQUE INDEX IF NOT EXISTS ix_grants_workspace_resource_principal ON grants (workspace_id, resource_kind, resource_id, principal_kind, principal_id);

                CREATE TABLE IF NOT EXISTS api_keys (
                    id uuid NOT NULL,
                    workspace_id uuid NOT NULL,
                    user_id uuid NOT NULL,
                    name character varying(100) NOT NULL,
                    prefix character varying(8) NOT NULL,
                    key_hash character varying(64) NOT NULL,
                    scopes text[] NOT NULL,
                    resource_scope text[],
                    role character varying(10) NOT NULL,
                    expires_at timestamp with time zone,
                    last_used_at timestamp with time zone,
                    revoked_at timestamp with time zone,
                    created_at timestamp with time zone NOT NULL,
                    CONSTRAINT pk_api_keys PRIMARY KEY (id));
                CREATE UNIQUE INDEX IF NOT EXISTS ix_api_keys_prefix ON api_keys (prefix);
                CREATE INDEX IF NOT EXISTS ix_api_keys_user_id ON api_keys (user_id);
                CREATE INDEX IF NOT EXISTS ix_api_keys_workspace_id_user_id ON api_keys (workspace_id, user_id);

                CREATE TABLE IF NOT EXISTS host_data_protection_keys (
                    id bigint GENERATED BY DEFAULT AS IDENTITY,
                    friendly_name character varying(200),
                    xml text NOT NULL,
                    created_at timestamp with time zone NOT NULL,
                    CONSTRAINT pk_host_data_protection_keys PRIMARY KEY (id));

                DROP TABLE IF EXISTS scim_users CASCADE;
                DROP TABLE IF EXISTS scim_tokens CASCADE;
                DROP TABLE IF EXISTS group_workspace_roles CASCADE;
                DROP TABLE IF EXISTS group_members CASCADE;
                DROP TABLE IF EXISTS groups CASCADE;
                DROP TABLE IF EXISTS embed_tokens CASCADE;
                DROP TABLE IF EXISTS invitations CASCADE;
                DROP TABLE IF EXISTS workspace_members CASCADE;
                DROP TABLE IF EXISTS user_passkeys CASCADE;
                DROP TABLE IF EXISTS user_logins CASCADE;
                DROP TABLE IF EXISTS user_sessions CASCADE;
                DROP TABLE IF EXISTS user_tokens CASCADE;
                DROP TABLE IF EXISTS workspaces CASCADE;
                DROP TABLE IF EXISTS users CASCADE;
                """);
            migrationBuilder.Sql($"DROP TABLE IF EXISTS \"{MigrationsHistory.TableFor(ModuleContexts.IdentityModule)}\";");

            // Every grant is a tenant's; a key is found by its prefix before the tenant is known, so it routes, as before.
            migrationBuilder.EnableWorkspaceRls("grants");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The platform's users, workspaces and sessions cannot be restored; going down leaves them absent.
        }
    }
}
