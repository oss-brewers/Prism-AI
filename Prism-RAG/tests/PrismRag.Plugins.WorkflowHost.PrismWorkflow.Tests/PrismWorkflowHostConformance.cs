using Npgsql;
using Prism.Workflows.Persistence;
using PrismRag.Abstractions.Agents;
using PrismRag.Conformance;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Adapters;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

/// <summary>
/// Two replicas of the Prism Workflow host, both with the <c>runs</c> role, on one database of their own, acting as the
/// application role so that the row-level policies apply. They share a checkpoint store and an event bus, as replicas
/// share the platform's; a kill stops a replica as a process that dies and puts a new first replica in its place. Leases
/// last three seconds, so that a takeover is quick on the real clock.
/// </summary>
public sealed class PrismWorkflowHostFixture : WorkflowHostFixture
{
    private readonly OverflowCheckpointStore _checkpoints = new();
    private readonly InMemoryEventBus _bus = new();
    private readonly List<(PrismWorkflowHost Host, PrismWorkflowDatabase Database)> _replicas = [];
    private string? _connectionString;
    private int _first;

    public override IWorkflowHost First => _replicas[_first].Host;

    public override IWorkflowHost Second => _replicas[1].Host;

    public override TimeSpan LeaseDuration => TimeSpan.FromSeconds(3);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _connectionString = await PrismWorkflowServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        await AddAsync("first");
        await AddAsync("second");
    }

    public override async Task KillFirstAsync(CancellationToken cancellationToken)
    {
        await _replicas[_first].Host.Runtime.KillAsync(cancellationToken);
        _first = _replicas.Count;
        await AddAsync($"first-{_first}");
    }

    public override bool? IsHeld(RunId run)
    {
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT lease_owner IS NOT NULL FROM prism_workflow.instances WHERE idempotency_key = @run", connection);
        command.Parameters.AddWithValue("run", run.ToString());
        return command.ExecuteScalar() is true;
    }

    public override async ValueTask DisposeAsync()
    {
        foreach (var (host, database) in _replicas)
        {
            await host.DisposeAsync();
            await database.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    private async Task AddAsync(string name)
    {
        var database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions { ConnectionString = _connectionString! });
        var runtime = PrismWorkflowRuntime.Create(new PrismWorkflowRuntimeParts
        {
            Options = new PrismWorkflowHostOptions { Replica = name, LeaseDuration = LeaseDuration, ObserveInterval = TimeSpan.FromMilliseconds(50) },
            Database = database,
            Workflows = Workflows,
            Checkpoints = _checkpoints,
            Observer = Observer,
            Control = new EventBusControlChannel(_bus, name, TimeProvider.System),
            RunsRole = true,
        });
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        _replicas.Add((new PrismWorkflowHost(runtime, ownsRuntime: true), database));
    }
}

[Trait("Category", "Conformance")]
public sealed class PrismWorkflowHostConformance(PrismWorkflowHostFixture fixture)
    : WorkflowHostConformanceTests<PrismWorkflowHostFixture>(fixture), IClassFixture<PrismWorkflowHostFixture>;
