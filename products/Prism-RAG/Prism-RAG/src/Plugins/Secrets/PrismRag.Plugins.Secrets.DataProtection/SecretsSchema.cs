using PrismRag.Plugins.Sdk;

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>The tables of the plugin, which the migrator creates (design document 02, section 4.10).</summary>
public static class SecretsSchema
{
    /// <summary>The name the scripts are recorded under.</summary>
    public const string Component = "secrets_dataprotection";

    /// <summary>The table of encrypted secrets.</summary>
    public const string SecretsTable = "secrets";

    /// <summary>
    /// The tables that carry a <c>tenant_id</c> without row-level security. A secret is encrypted with a purpose
    /// that names its workspace, so a row copied or moved to another workspace cannot be decrypted there: the
    /// isolation is cryptographic, and the store reads rows for any workspace whose secret it is asked for.
    /// </summary>
    public static IReadOnlyList<string> CryptographicallyIsolatedTables { get; } = [SecretsTable];

    /// <summary>The scripts, oldest first.</summary>
    public static PluginSchema Schema { get; } = new(Component, [new("20261126_initial", Initial), new("20261227_tenant", Tenant)]);

    // C6.1: the tenant is a string; the column that held the workspace's uuid becomes tenant_id, text of at most 64 characters.
    private const string Tenant = """
        DO $tenant$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'secrets' AND column_name = 'workspace_id') THEN
                ALTER TABLE secrets ALTER COLUMN workspace_id TYPE character varying(64) USING workspace_id::text;
                ALTER TABLE secrets RENAME COLUMN workspace_id TO tenant_id;
            END IF;
        END
        $tenant$;
        """;

    private const string Initial = """
        CREATE TABLE secrets (
            id uuid PRIMARY KEY,
            workspace_id uuid NULL,
            name varchar(200) NOT NULL,
            ciphertext bytea NOT NULL,
            created_at timestamptz NOT NULL,
            rotated_at timestamptz NULL
        );
        CREATE INDEX ix_secrets_workspace ON secrets (workspace_id);

        CREATE TABLE data_protection_keys (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            friendly_name varchar(200) NULL,
            xml text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        """;
}
