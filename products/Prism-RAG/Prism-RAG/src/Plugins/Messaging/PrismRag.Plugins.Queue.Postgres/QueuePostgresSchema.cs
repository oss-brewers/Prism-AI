using PrismRag.Plugins.Sdk;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>The tables of the plugin, which the migrator creates (design document 02, section 8.2).</summary>
public static class QueuePostgresSchema
{
    /// <summary>The name the scripts are recorded under.</summary>
    public const string Component = "queue_postgres";

    /// <summary>The table of waiting and leased jobs. Its <c>tenant_id</c> routes; the queue reads it across workspaces.</summary>
    public const string JobsTable = "jobs";

    /// <summary>The table of jobs that were given up on.</summary>
    public const string DeadLettersTable = "job_dead_letters";

    /// <summary>The table of published events. Its <c>tenant_id</c> routes; every subscription reads it.</summary>
    public const string EventsTable = "bus_events";

    /// <summary>
    /// The tables that carry a <c>tenant_id</c> to route work, not to isolate it, and so have no row-level
    /// security: every worker and every subscription reads them across workspaces.
    /// </summary>
    public static IReadOnlyList<string> RoutingTables { get; } = [JobsTable, DeadLettersTable, EventsTable];

    /// <summary>The scripts, oldest first.</summary>
    public static PluginSchema Schema { get; } = new(Component, [new("20261125_initial", Initial), new("20261227_tenant", Tenant)]);

    // C6.1: the tenant is a string; the column that held the workspace's uuid becomes tenant_id, text of at most 64 characters.
    private const string Tenant = """
        DO $tenant$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'jobs' AND column_name = 'workspace_id') THEN
                ALTER TABLE jobs ALTER COLUMN workspace_id TYPE character varying(64) USING workspace_id::text;
                ALTER TABLE jobs RENAME COLUMN workspace_id TO tenant_id;
            END IF;
        END
        $tenant$;
        DO $tenant$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'job_dead_letters' AND column_name = 'workspace_id') THEN
                ALTER TABLE job_dead_letters ALTER COLUMN workspace_id TYPE character varying(64) USING workspace_id::text;
                ALTER TABLE job_dead_letters RENAME COLUMN workspace_id TO tenant_id;
            END IF;
        END
        $tenant$;
        DO $tenant$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'bus_events' AND column_name = 'workspace_id') THEN
                ALTER TABLE bus_events ALTER COLUMN workspace_id TYPE character varying(64) USING workspace_id::text;
                ALTER TABLE bus_events RENAME COLUMN workspace_id TO tenant_id;
            END IF;
        END
        $tenant$;
        """;

    private const string Initial = """
        CREATE TABLE jobs (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            queue varchar(200) NOT NULL,
            job_id varchar(200) NOT NULL,
            job_type varchar(200) NOT NULL,
            payload jsonb NOT NULL,
            workspace_id uuid NULL,
            fair_key varchar(200) NULL,
            priority integer NOT NULL DEFAULT 0,
            dedup_key varchar(300) NULL,
            status varchar(10) NOT NULL DEFAULT 'ready',
            available_at timestamptz NOT NULL,
            attempt integer NOT NULL DEFAULT 0,
            max_attempts integer NOT NULL,
            lease_token uuid NULL,
            lease_owner varchar(200) NULL,
            lease_until timestamptz NULL,
            enqueued_at timestamptz NOT NULL,
            last_error text NULL,
            CONSTRAINT ck_jobs_status CHECK (status IN ('ready', 'leased'))
        );
        CREATE INDEX ix_jobs_ready ON jobs (queue, available_at) WHERE status = 'ready';
        CREATE INDEX ix_jobs_leased ON jobs (queue, lease_until) WHERE status = 'leased';
        CREATE UNIQUE INDEX ux_jobs_dedup_key ON jobs (queue, dedup_key) WHERE dedup_key IS NOT NULL;
        CREATE UNIQUE INDEX ux_jobs_lease_token ON jobs (lease_token) WHERE lease_token IS NOT NULL;

        CREATE TABLE job_dead_letters (
            id bigint PRIMARY KEY,
            queue varchar(200) NOT NULL,
            job_id varchar(200) NOT NULL,
            job_type varchar(200) NOT NULL,
            payload jsonb NOT NULL,
            workspace_id uuid NULL,
            fair_key varchar(200) NULL,
            priority integer NOT NULL,
            attempt integer NOT NULL,
            reason text NOT NULL,
            enqueued_at timestamptz NOT NULL,
            dead_at timestamptz NOT NULL
        );
        CREATE INDEX ix_job_dead_letters_queue ON job_dead_letters (queue, dead_at);

        CREATE SEQUENCE job_fair_turns;
        CREATE TABLE job_fair_keys (
            queue varchar(200) NOT NULL,
            fair_key varchar(200) NOT NULL,
            last_turn bigint NOT NULL,
            PRIMARY KEY (queue, fair_key)
        );

        CREATE SEQUENCE lease_fencing_tokens;
        CREATE TABLE leases (
            resource varchar(300) PRIMARY KEY,
            owner uuid NOT NULL,
            fencing_token bigint NOT NULL,
            expires_at timestamptz NOT NULL
        );

        CREATE TABLE bus_subscriptions (
            name varchar(200) PRIMARY KEY,
            created_at timestamptz NOT NULL
        );
        CREATE TABLE bus_events (
            sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            id varchar(200) NOT NULL,
            type varchar(200) NOT NULL,
            occurred_at timestamptz NOT NULL,
            payload text NOT NULL,
            workspace_id uuid NULL,
            trace_parent varchar(100) NULL,
            published_at timestamptz NOT NULL
        );
        CREATE INDEX ix_bus_events_published_at ON bus_events (published_at);
        CREATE TABLE bus_deliveries (
            subscription varchar(200) NOT NULL REFERENCES bus_subscriptions (name) ON DELETE CASCADE,
            event_sequence bigint NOT NULL REFERENCES bus_events (sequence) ON DELETE CASCADE,
            attempts integer NOT NULL DEFAULT 0,
            available_at timestamptz NOT NULL,
            lease_until timestamptz NULL,
            last_error text NULL,
            dead_at timestamptz NULL,
            PRIMARY KEY (subscription, event_sequence)
        );
        CREATE INDEX ix_bus_deliveries_due ON bus_deliveries (subscription, available_at) WHERE dead_at IS NULL;
        CREATE INDEX ix_bus_deliveries_event ON bus_deliveries (event_sequence);
        """;
}
