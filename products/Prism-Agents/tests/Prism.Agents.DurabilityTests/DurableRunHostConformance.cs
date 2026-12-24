using System.Collections.Concurrent;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DurabilityTests;

/// <summary>The fixture of <c>TCK-RUNHOST</c> on the Prism AI Workflow host whose processes share persistent stores (plan 05, WP-4.13; design
/// 08, section 8): the first process runs the suite's cases; a durable case starts a second process over the same database, and the first is
/// stopped when the case ends.</summary>
public abstract class DurableRunHostFixture : IRunHostFixture, IAsyncLifetime
{
    private readonly ConcurrentBag<DurableRig> _rigs = [];
    private ScriptedHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await ScriptedHost.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var rig in _rigs)
        {
            await rig.DisposeAsync();
        }

        await _host.DisposeAsync();
    }

    public async ValueTask<IRunHostUnderTest> StartAsync(IRunStepper stepper, CancellationToken ct)
    {
        var rig = new DurableRig(await BackendAsync());
        _rigs.Add(rig);
        var lifecycle = new RecordingLifecycleHandler();
        await rig.StartAsync("tck-a", _host.Process(stepper, lifecycle));
        return new UnderTest(rig, _host, lifecycle);
    }

    protected abstract Task<DurableBackend> BackendAsync();

    private sealed class UnderTest(DurableRig rig, ScriptedHost host, RecordingLifecycleHandler lifecycle) : IRunHostUnderTest
    {
        public IRunHost Host { get; } = rig.Processes[0].Host;

        public RecordingLifecycleHandler Lifecycle { get; } = lifecycle;

        public async ValueTask AdmitAsync(TenantId tenant, RunId run, CancellationToken ct) => await ScriptedHost.AdmitAsync(rig.Processes[0].Get<IRunStore>(), tenant, run, ct);

        public async ValueTask<IRunHost?> StartSecondInstanceAsync(IRunStepper stepper, CancellationToken ct) =>
            (await rig.StartAsync("tck-b", host.Process(stepper))).Host;

        // The first process stops; a second one, which a durable case started, stops with the fixture.
        public ValueTask DisposeAsync() => rig.Processes[0].DisposeAsync();
    }
}

/// <summary>The fixture over PostgreSQL: each case a database of its own, on the server of the collection.</summary>
public sealed class PostgreSqlRunHostFixture : DurableRunHostFixture
{
    protected override Task<DurableBackend> BackendAsync() =>
        (PostgresServer.Current ?? throw new InvalidOperationException("The PostgreSQL server of the collection has not started.")).NewBackendAsync();
}

/// <summary>The fixture over the in-memory stores, gated as the PostgreSQL ones are.</summary>
public sealed class InMemoryDurableRunHostFixture : DurableRunHostFixture
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary><c>TCK-RUNHOST</c>, its durable cases included, on the Prism AI Workflow host with Prism AI Workflow's and Prism-Agents' PostgreSQL
/// stores (release criterion 4; plan 05, WP-4.13).</summary>
[Trait("Category", "Conformance")]
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlRunHostConformance(PostgreSqlRunHostFixture fixture)
    : RunHostConformanceTests<PostgreSqlRunHostFixture>(fixture), IClassFixture<PostgreSqlRunHostFixture>;

/// <summary><c>TCK-RUNHOST</c> on the rig of this tier over the in-memory stores: the same fixture, which proves it before PostgreSQL does.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryDurableRunHostConformance(InMemoryDurableRunHostFixture fixture)
    : RunHostConformanceTests<InMemoryDurableRunHostFixture>(fixture), IClassFixture<InMemoryDurableRunHostFixture>;
