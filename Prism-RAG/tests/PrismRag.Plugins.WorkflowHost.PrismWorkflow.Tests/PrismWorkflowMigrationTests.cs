using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

[Trait("Category", "Integration")]
public sealed class PrismWorkflowMigrationTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_migrator_s_scripts__create_schema_prism_workflow_on_an_empty_database__every_table_under_the_row_level_policy()
    {
        var connectionString = await PrismWorkflowServer.CreateDatabaseAsync(Cancellation);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname, c.relrowsecurity, EXISTS (SELECT FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'workspace_isolation')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prism_workflow' AND c.relkind = 'r'
            """,
            connection);
        var tables = new Dictionary<string, (bool Secured, bool Policy)>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(Cancellation))
        {
            while (await reader.ReadAsync(Cancellation))
            {
                tables[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2));
            }
        }

        tables.Keys.Should().BeEquivalentTo(PrismWorkflowSchema.TableNames);
        tables.Values.Should().OnlyContain(table => table.Secured && table.Policy, "every table carries the workspace policy");
        await using var role = new NpgsqlCommand($"SELECT has_schema_privilege('{PrismWorkflowSchema.ApplicationRole}', 'prism_workflow', 'USAGE')", connection);
        (await role.ExecuteScalarAsync(Cancellation)).Should().Be(true, "the application role reads and writes the rows");
    }

    [Fact]
    public async Task A_host__refuses_to_start_against_an_older_version_of_the_schema()
    {
        var connectionString = await PrismWorkflowServer.CreateDatabaseAsync(Cancellation);
        await using var database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions { ConnectionString = connectionString, ApplicationRole = null });

        Func<Task> unrecorded = () => PrismWorkflowSchemaCheck.EnsureCurrentAsync(database, Cancellation);
        await unrecorded.Should().ThrowAsync<InvalidOperationException>().WithMessage("*older than this build*");

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(Cancellation);
            await using var history = new NpgsqlCommand(
                $"CREATE TABLE \"{PrismWorkflowSchemaCheck.HistoryTable}\" (migration_id varchar(150) PRIMARY KEY, product_version varchar(32) NOT NULL); INSERT INTO \"{PrismWorkflowSchemaCheck.HistoryTable}\" VALUES ('20261201_older', '0.1.0')",
                connection);
            await history.ExecuteNonQueryAsync(Cancellation);
            await unrecorded.Should().ThrowAsync<InvalidOperationException>("a schema without this build's last script is older");

            await using var current = new NpgsqlCommand($"INSERT INTO \"{PrismWorkflowSchemaCheck.HistoryTable}\" VALUES (@id, '0.1.0')", connection);
            current.Parameters.AddWithValue("id", PrismWorkflowSchema.Schema.Scripts[^1].Id);
            await current.ExecuteNonQueryAsync(Cancellation);
        }

        await PrismWorkflowSchemaCheck.EnsureCurrentAsync(database, Cancellation);
    }
}

/// <summary>On a host without the <c>runs</c> role no dispatcher or sweeper runs, and starts are still accepted.</summary>
[Trait("Category", "Component")]
public sealed class PrismWorkflowRoleGateTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_the_runs_role__no_dispatcher_or_sweeper_runs__and_starts_are_still_accepted()
    {
        var connectionString = await PrismWorkflowServer.CreateDatabaseAsync(Cancellation);
        await using var database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions { ConnectionString = connectionString });
        var workflows = new KitWorkflows();
        await using var host = new PrismWorkflowHost(Runtime(database, workflows, runsRole: false), ownsRuntime: true);
        await host.Runtime.StartAsync(Cancellation);
        var workspace = WorkspaceId.New();
        var (detached, interactive) = (RunId.New(), RunId.New());

        await host.StartAsync(new HostStartRequest(detached, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("detached"), HostStartMode.Detached), Cancellation);
        await host.StartAsync(new HostStartRequest(interactive, workspace, KitWorkflows.Ref(KitWorkflows.Linear), KitWorkflows.Input("interactive"), HostStartMode.Interactive), Cancellation);
        await foreach (var _ in host.ObserveAsync(interactive, workspace, 0, Cancellation))
        {
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);

        host.Runtime.BackgroundServices.Should().BeEmpty("a host without the runs role runs no dispatcher and no sweeper");
        (await host.GetStateAsync(detached, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Pending, "a detached start is accepted and waits for a replica with the runs role");
        (await host.GetStateAsync(interactive, workspace, Cancellation))!.Status.Should().Be(HostRunStatus.Completed, "an interactive start runs in the process that started it");
    }

    [Fact]
    public async Task With_the_runs_role__the_dispatcher_and_the_approval_sweeper_run__and_nothing_else()
    {
        var connectionString = await PrismWorkflowServer.CreateDatabaseAsync(Cancellation);
        await using var database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions { ConnectionString = connectionString });
        await using var host = new PrismWorkflowHost(Runtime(database, new KitWorkflows(), runsRole: true), ownsRuntime: true);

        host.Runtime.BackgroundServices.Should().BeEquivalentTo("DispatcherService", "DrainService", "ExpirySweeperService");
    }

    private static PrismWorkflowRuntime Runtime(PrismWorkflowDatabase database, IWorkflowSource workflows, bool runsRole) => PrismWorkflowRuntime.Create(new PrismWorkflowRuntimeParts
    {
        Options = new PrismWorkflowHostOptions { Replica = runsRole ? "runs" : "api", ObserveInterval = TimeSpan.FromMilliseconds(50) },
        Database = database,
        Workflows = workflows,
        Checkpoints = new Prism.Workflows.Persistence.OverflowCheckpointStore(),
        RunsRole = runsRole,
    });
}
