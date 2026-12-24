using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Conformance.Tests;

/// <summary>Two replicas of the in-memory workflow host on one state, on a fake clock.</summary>
public sealed class InMemoryWorkflowHostFixture : WorkflowHostFixture
{
    private readonly FakeTimeProvider _clock = new();
    private readonly InMemoryWorkflowHostState _state = new();
    // Every replica made, disposed with the fixture; the first two are the first and second replicas, and a kill
    // puts a new first replica in place of the dead one.
    private readonly List<InMemoryWorkflowHost> _replicas = [];
    private int _first;

    public InMemoryWorkflowHostFixture()
    {
        Replica("first");
        Replica("second");
    }

    public override IWorkflowHost First => _replicas[_first];

    public override IWorkflowHost Second => _replicas[1];

    public override async Task KillFirstAsync(CancellationToken cancellationToken)
    {
        var dead = _replicas[_first];
        dead.Kill();
        await dead.IdleAsync().WaitAsync(cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
        _first = _replicas.Count;
        Replica($"first-{_first}");
    }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _clock.Advance(duration);
        return Task.CompletedTask;
    }

    public override bool? IsHeld(RunId run) => _state.HolderOf(run) is not null;

    public override async ValueTask DisposeAsync()
    {
        foreach (var replica in _replicas)
        {
            await replica.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    private void Replica(string name) =>
        _replicas.Add(InMemoryWorkflowHost.Create(_state, Workflows, Observer, _clock, new InMemoryWorkflowHostOptions { Replica = name, LeaseDuration = LeaseDuration }));
}

[Trait("Category", "Conformance")]
public sealed class InMemoryWorkflowHostConformance(InMemoryWorkflowHostFixture fixture)
    : WorkflowHostConformanceTests<InMemoryWorkflowHostFixture>(fixture), IClassFixture<InMemoryWorkflowHostFixture>;
