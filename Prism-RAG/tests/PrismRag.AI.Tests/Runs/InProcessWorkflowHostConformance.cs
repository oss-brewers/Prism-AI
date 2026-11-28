using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Tests.Runs;

/// <summary>
/// Two replicas of the built-in host, both with the <c>runs</c> role, on a database of their own and a fake clock the
/// kit moves; a kill puts a new first replica in place of the dead one.
/// </summary>
public sealed class InProcessWorkflowHostFixture : WorkflowHostFixture
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
    private readonly List<RunsReplica> _replicas = [];
    private string? _database;
    private int _first;

    public override IWorkflowHost First => _replicas[_first].Host;

    public override IWorkflowHost Second => _replicas[1].Host;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _database = await RunsServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        await AddAsync("first");
        await AddAsync("second");
    }

    public override async Task KillFirstAsync(CancellationToken cancellationToken)
    {
        await _replicas[_first].KillAsync();
        _first = _replicas.Count;
        await AddAsync($"first-{_first}");
    }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _clock.Advance(duration);
        return Task.CompletedTask;
    }

    public override bool? IsHeld(RunId run)
    {
        using var connection = new NpgsqlConnection(_database);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT lease_owner IS NOT NULL FROM runs WHERE id = @run", connection);
        command.Parameters.AddWithValue("run", run.Value);
        return command.ExecuteScalar() is true;
    }

    public override async ValueTask DisposeAsync()
    {
        foreach (var replica in _replicas)
        {
            await replica.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    private async Task AddAsync(string name) =>
        _replicas.Add(await RunsReplica.StartAsync(_database!, _clock, name, new ReplicaOptions
        {
            LeaseDuration = LeaseDuration,
            Configure = services =>
            {
                services.AddSingleton<IWorkflowSource>(Workflows);
                services.AddSingleton<IHostRunObserver>(Observer);
            },
        }));
}

[Trait("Category", "Conformance")]
public sealed class InProcessWorkflowHostConformance(InProcessWorkflowHostFixture fixture)
    : WorkflowHostConformanceTests<InProcessWorkflowHostFixture>(fixture), IClassFixture<InProcessWorkflowHostFixture>;
