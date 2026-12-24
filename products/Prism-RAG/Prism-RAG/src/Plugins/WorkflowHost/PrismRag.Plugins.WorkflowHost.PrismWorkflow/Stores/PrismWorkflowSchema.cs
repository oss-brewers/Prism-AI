using PrismRag.Plugins.Sdk;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// The tables of Prism Workflow's stores, in the schema <c>prism_workflow</c> of the platform's database, which the migrator creates
/// (design document 04, section 6.7). A Prism Workflow tenant is a workspace id in its text form; every table derives
/// <c>workspace_id</c> from it and carries the row-level policy of design document 02, section 7: a session sees the rows
/// of its workspace, or every row in the system scope. A tenant that is not a workspace id has no workspace, and its
/// rows are seen in the system scope only.
/// </summary>
public static class PrismWorkflowSchema
{
    /// <summary>The name the scripts are recorded under.</summary>
    public const string Component = "workflowhost_prismworkflow";

    /// <summary>The schema of the tables.</summary>
    public const string Name = "prism_workflow";

    /// <summary>The role the hosts act as; the scripts let it read and write the rows.</summary>
    public const string ApplicationRole = "prismrag_app";

    /// <summary>The setting that holds the session's workspace, as the platform's policies read it.</summary>
    public const string WorkspaceSetting = "prismrag.workspace_id";

    /// <summary>The setting that says the session runs in the system scope.</summary>
    public const string ScopeSetting = "prismrag.scope";

    /// <summary>The value of <see cref="ScopeSetting"/> in the system scope.</summary>
    public const string SystemScope = "system";

    /// <summary>The tables, each with a workspace column and the policy.</summary>
    public static IReadOnlyList<string> TableNames { get; } = ["instances", "events", "logs", "approvals", "approval_decisions", "requests", "gate_policies", "audit"];

    /// <summary>The scripts, oldest first.</summary>
    public static PluginSchema Schema { get; } = new(Component, [new("20261212_initial", Initial())]);

    // The workspace of a tenant: ws_ and 32 lower-case hexadecimal digits name a workspace.
    private const string WorkspaceOfTenant = "CASE WHEN tenant_id ~ '^ws_[0-9a-f]{32}$' THEN substr(tenant_id, 4)::uuid END";

    // As the platform's policy reads it (RelationalDialect): a session that said no workspace sees nothing.
    private const string Isolation = "(workspace_id = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = 'system')";

    // Host-wide gate policies have no tenant, and every workspace's runs read them.
    private const string GateIsolation = "((workspace_id IS NULL AND tenant_id = '') OR " + Isolation + ")";

    // The policy of every table; the gate policies admit the host-wide ones besides.
    private static string Policies() => string.Concat(TableNames.Select(table =>
    {
        var predicate = table == "gate_policies" ? GateIsolation : Isolation;
        return $"""

            ALTER TABLE {Name}.{table} ENABLE ROW LEVEL SECURITY;
            CREATE POLICY workspace_isolation ON {Name}.{table} USING {predicate} WITH CHECK {predicate};
            """;
    })) + Environment.NewLine;

    private static string Initial() => Tables + Policies() + Grants;

    private const string Tables = $"""
        DO $role$
        BEGIN
            -- The platform's migrator creates the role first; a database migrated by this script alone, as a test's,
            -- gets it here. The lock is the platform's own, so the two never race.
            PERFORM pg_advisory_xact_lock(5787760245703920709);
            IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '{ApplicationRole}') THEN
                CREATE ROLE {ApplicationRole} NOLOGIN;
            END IF;
        EXCEPTION
            WHEN duplicate_object OR unique_violation THEN NULL;
        END
        $role$;

        CREATE SCHEMA IF NOT EXISTS {Name};

        CREATE TABLE {Name}.instances (
            instance_id varchar(100) PRIMARY KEY,
            tenant_id varchar(200) NOT NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            workflow_name varchar(400) NOT NULL,
            workflow_version varchar(200) NOT NULL,
            status varchar(30) NOT NULL,
            context_json text NULL,
            result_json text NULL,
            terminal_reason text NULL,
            attempt_count integer NOT NULL DEFAULT 0,
            max_attempts integer NOT NULL DEFAULT 5,
            next_retry_at timestamptz NULL,
            latest_checkpoint_id varchar(200) NULL,
            lease_owner varchar(200) NULL,
            lease_expires_at timestamptz NULL,
            correlation_id varchar(200) NULL,
            idempotency_key varchar(300) NULL,
            rerun_of_instance_id varchar(100) NULL,
            cancellation_requested boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL,
            started_at timestamptz NULL,
            completed_at timestamptz NULL,
            updated_at timestamptz NOT NULL,
            version bigint NOT NULL DEFAULT 0
        );
        CREATE UNIQUE INDEX ux_instances_idempotency_key ON {Name}.instances (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL;
        CREATE INDEX ix_instances_claimable ON {Name}.instances (created_at) WHERE status IN ('Pending', 'Running', 'RetryScheduled', 'Dispatchable', 'AwaitingInput', 'AwaitingApproval', 'Suspended');
        CREATE INDEX ix_instances_tenant ON {Name}.instances (tenant_id, created_at);

        CREATE TABLE {Name}.events (
            instance_id varchar(100) NOT NULL,
            sequence bigint NOT NULL,
            tenant_id varchar(200) NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            event_type varchar(200) NOT NULL,
            executor_id varchar(400) NULL,
            superstep integer NULL,
            payload_json text NOT NULL,
            trace_id varchar(200) NULL,
            workflow_name varchar(400) NULL,
            occurred_at timestamptz NOT NULL,
            PRIMARY KEY (instance_id, sequence)
        );

        CREATE TABLE {Name}.logs (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            instance_id varchar(100) NOT NULL,
            tenant_id varchar(200) NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            sequence bigint NOT NULL,
            level varchar(40) NOT NULL,
            executor_id varchar(400) NULL,
            superstep integer NULL,
            message text NOT NULL,
            exception_type varchar(400) NULL,
            stack_trace text NULL,
            trace_id varchar(200) NULL,
            logged_at timestamptz NOT NULL
        );
        CREATE INDEX ix_logs_instance ON {Name}.logs (instance_id, logged_at, id);

        CREATE TABLE {Name}.approvals (
            approval_id varchar(100) PRIMARY KEY,
            instance_id varchar(100) NOT NULL,
            tenant_id varchar(200) NOT NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            state varchar(30) NOT NULL,
            created_at timestamptz NOT NULL,
            expires_at timestamptz NOT NULL,
            request_json text NOT NULL
        );
        CREATE INDEX ix_approvals_instance ON {Name}.approvals (instance_id, created_at);
        CREATE INDEX ix_approvals_pending ON {Name}.approvals (expires_at) WHERE state = 'Pending';

        CREATE TABLE {Name}.approval_decisions (
            approval_id varchar(100) NOT NULL REFERENCES {Name}.approvals (approval_id) ON DELETE CASCADE,
            decider_key varchar(400) NOT NULL,
            tenant_id varchar(200) NOT NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            position bigint GENERATED ALWAYS AS IDENTITY,
            decision_json text NOT NULL,
            PRIMARY KEY (approval_id, decider_key)
        );

        CREATE TABLE {Name}.requests (
            instance_id varchar(100) NOT NULL,
            request_id varchar(200) NOT NULL,
            tenant_id varchar(200) NOT NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            port_id varchar(400) NOT NULL,
            request_json text NULL,
            response_type text NULL,
            state varchar(30) NOT NULL,
            response_json text NULL,
            answered_by varchar(400) NULL,
            created_at timestamptz NOT NULL,
            answered_at timestamptz NULL,
            PRIMARY KEY (instance_id, request_id)
        );

        CREATE TABLE {Name}.gate_policies (
            tenant_id varchar(200) NOT NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            workflow_name varchar(400) NOT NULL,
            workflow_version varchar(200) NOT NULL,
            instance_id varchar(100) NOT NULL,
            executor_id varchar(400) NOT NULL,
            gate_json text NOT NULL
        );
        CREATE UNIQUE INDEX ux_gate_policies_scope ON {Name}.gate_policies (lower(tenant_id), lower(workflow_name), lower(workflow_version), lower(instance_id), lower(executor_id));

        CREATE TABLE {Name}.audit (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            instance_id varchar(100) NULL,
            tenant_id varchar(200) NULL,
            workspace_id uuid GENERATED ALWAYS AS ({WorkspaceOfTenant}) STORED,
            action varchar(200) NOT NULL,
            approval_id varchar(100) NULL,
            actor_id varchar(400) NOT NULL,
            reason text NULL,
            detail text NULL,
            occurred_at timestamptz NOT NULL
        );
        CREATE INDEX ix_audit_instance ON {Name}.audit (instance_id, occurred_at);

        """;

    private const string Grants = $"""
        GRANT USAGE ON SCHEMA {Name} TO {ApplicationRole};
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {Name} TO {ApplicationRole};
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {Name} TO {ApplicationRole};
        """;
}
