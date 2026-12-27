using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Infrastructure.Health;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T2.2 and T7.2: the sources record each read of the store for the health page and trace each build; the health page says what the
/// last read was; the cache keeps a test artefact until its expiry and forgets a build that failed only when it is still the one it holds.</summary>
[Trait("Category", "Unit")]
public sealed class SourceCoverageTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private readonly ActivityListener _listener = new()
    {
        // By name: the listener sees the sources while StudioTelemetry is being initialised.
        ShouldListenTo = source => source.Name == "Prism.Studio.Runtime",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    private readonly FakeTimeProvider _time = new(Now);

    public SourceCoverageTests() => ActivitySource.AddActivityListener(_listener);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _listener.Dispose();

    private static AgentDefinition Definition() => new AgentBuilder("support--triage").WithInstructions("x").UseModel("a/b").Build();

    private (StudioAgentSource Source, MemoryReader Reader, ArtefactReadMonitor Monitor) AgentSource(params PublishedArtefact[] artefacts)
    {
        var reader = new MemoryReader(artefacts);
        var builder = Substitute.For<IAgentPlanBuilder>();
        builder.Schema.Returns(AgentPlan.Schema);
        builder.BuildAsync(Arg.Any<PublishedArtefact>(), Arg.Any<CancellationToken>()).Returns(_ => ValueTask.FromResult(Definition()));
        var monitor = new ArtefactReadMonitor(_time);
        return (new StudioAgentSource(reader, new AgentPlanBuilders([builder]), new BuiltDefinitionCache(_time), monitor), reader, monitor);
    }

    private static async Task<HealthCheckView> HealthAsync(ArtefactReadMonitor monitor) => (await new ArtefactReadHealth(monitor).ReadAsync(Plans.Acme, Ct)).Single();

    [Fact]
    public async Task The_agent_source_records_its_reads_and_the_health_page_says_how_the_last_went()
    {
        var artefact = Plans.Artefact(Plans.Minimal());
        var (source, reader, monitor) = AgentSource(artefact);
        monitor.Last.Should().BeNull();
        var before = await HealthAsync(monitor);
        (before.Name, before.Status, before.At).Should().Be((ArtefactReadHealth.Name, HealthState.Healthy, (DateTimeOffset?)null));

        (await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct)).Should().NotBeNull();
        (await source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct)).Should().NotBeNull("the second lookup is the cache's");
        (await source.FindAsync(artefact.Ref.Name, "unknown", new TenantId("acme"), Ct)).Should().BeNull();
        monitor.Last.Should().Be((StudioAgentSource.Reader, Now, true));
        var healthy = await HealthAsync(monitor);
        (healthy.Status, healthy.At).Should().Be((HealthState.Healthy, (DateTimeOffset?)Now));

        reader.Failure = new TimeoutException("The database did not answer.");
        _time.Advance(TimeSpan.FromMinutes(1));
        await FluentActions.Awaiting(() => source.FindAsync(artefact.Ref.Name, artefact.Ref.Version, new TenantId("acme"), Ct).AsTask()).Should().ThrowAsync<TimeoutException>();
        monitor.Last.Should().Be((StudioAgentSource.Reader, Now.AddMinutes(1), false));
        var degraded = await HealthAsync(monitor);
        (degraded.Status, degraded.At).Should().Be((HealthState.Degraded, (DateTimeOffset?)Now.AddMinutes(1)));
    }

    [Fact]
    public async Task The_workflow_source_records_its_reads_and_a_failure()
    {
        var reader = new MemoryReader(Flows.Artefact(Flows.Plumbing));
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IServiceProvider>(sp => sp);
        var provider = services.BuildServiceProvider();
        var monitor = new ArtefactReadMonitor(_time);
        var source = new StudioWorkflowSource(reader, new FlowPlanBuilders([new FlowPlanBuilderV1(provider.GetRequiredService<FlowWiring>(), provider)]), new FlowPlanCache(), monitor);

        (await source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "acme"), Ct)).Should().NotBeNull();
        (await source.FindAsync(new WorkflowLookup(Flows.Name, "9.9.9", "acme"), Ct)).Should().BeNull();
        monitor.Last.Should().Be((StudioWorkflowSource.Reader, Now, true));
        reader.Failure = new TimeoutException("The database did not answer.");

        await FluentActions.Awaiting(() => source.FindAsync(new WorkflowLookup(Flows.Name, "1.0.0", "acme"), Ct).AsTask()).Should().ThrowAsync<TimeoutException>();
        monitor.Last!.Value.Ok.Should().BeFalse();
        await FluentActions.Awaiting(() => source.FindAsync(null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task A_test_artefacts_definition_is_used_until_its_expiry()
    {
        var cache = new BuiltDefinitionCache(_time);
        var artefact = Plans.Artefact(Plans.Minimal(), expiresAt: Now.AddMinutes(5));
        var builds = 0;
        ValueTask<AgentDefinition> Build()
        {
            builds++;
            return ValueTask.FromResult(Definition());
        }

        var first = await cache.GetOrBuildAsync(artefact, Build);
        (await cache.GetOrBuildAsync(artefact, Build)).Should().BeSameAs(first);
        builds.Should().Be(1);
        await FluentActions.Awaiting(() => cache.GetOrBuildAsync(null!, Build).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => cache.GetOrBuildAsync(artefact, null!).AsTask()).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task A_build_that_fails_after_its_entry_was_replaced_or_evicted_leaves_the_newer_entry()
    {
        var cache = new BuiltDefinitionCache(_time, capacity: 1);
        var expiring = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "e"), expiresAt: Now.AddMinutes(1));
        var slow = new TaskCompletionSource<AgentDefinition>();
        var failing = cache.GetOrBuildAsync(expiring, async () => await slow.Task);
        _time.Advance(TimeSpan.FromMinutes(2));
        var replacement = Definition();
        (await cache.GetOrBuildAsync(expiring, () => ValueTask.FromResult(replacement))).Should().BeSameAs(replacement);
        slow.SetException(new InvalidOperationException("broken"));
        await FluentActions.Awaiting(() => failing.AsTask()).Should().ThrowAsync<InvalidOperationException>();
        cache.Count.Should().Be(1, "the newer entry stays");

        var a = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "a"));
        var b = Plans.Artefact(Plans.Minimal(p => p["instructions"] = "b"));
        var slower = new TaskCompletionSource<AgentDefinition>();
        var evicted = cache.GetOrBuildAsync(a, async () => await slower.Task);
        await cache.GetOrBuildAsync(b, () => ValueTask.FromResult(Definition()));
        slower.SetException(new InvalidOperationException("broken"));
        await FluentActions.Awaiting(() => evicted.AsTask()).Should().ThrowAsync<InvalidOperationException>();
        cache.Count.Should().Be(1);
    }

    [Fact]
    public async Task An_instances_run_is_its_key_its_depth_its_inputs_and_its_environment_where_the_host_has_them()
    {
        var artefact = Flows.Artefact(Flows.Plumbing);
        var plan = Flows.Plumbing;
        var instances = Substitute.For<IInstanceStore>();
        instances.GetAsync("keyed", Arg.Any<CancellationToken>()).Returns(new WorkflowInstance
        {
            InstanceId = "keyed",
            TenantId = "acme",
            WorkflowName = Flows.Name,
            WorkflowVersion = "1.0.0",
            Status = InstanceStatus.Running,
            IdempotencyKey = "run_42",
            ContextJson = new AgentRunInput { Query = "hi", Depth = 2 }.ToJson().GetRawText(),
            CreatedAt = Now,
            UpdatedAt = Now,
        });
        var environment = Substitute.For<IEnvironmentVariableSource>();
        environment.ResolveAsync(Arg.Any<ArtefactRef>(), Arg.Any<WorkspaceId>(), Arg.Any<IReadOnlyList<CanvasEnvironmentVariable>>(), Arg.Any<CancellationToken>())
            .Returns(new EnvironmentVariables(new Dictionary<string, string> { ["REGION"] = "eu" }));
        var withStore = new ServiceCollection().AddSingleton(instances).BuildServiceProvider();
        var withEnvironment = new ServiceCollection().AddSingleton(environment).BuildServiceProvider();
        var bare = new ServiceCollection().BuildServiceProvider();
        WorkflowBuildContext Context(string instance, IServiceProvider? services) => new(instance, "acme", Flows.Name, "1.0.0", 1, services, (_, _) => throw new NotSupportedException());

        var keyed = await RunActivation.FromInstanceAsync(Context("keyed", withStore), artefact, plan, withEnvironment, Ct);
        var fromHost = await RunActivation.FromInstanceAsync(Context("keyed", null), artefact, plan, withStore, Ct);
        var unknown = await RunActivation.FromInstanceAsync(Context("unknown", bare), artefact, plan, withStore, Ct);
        var storeless = await RunActivation.FromInstanceAsync(Context("storeless", null), artefact, plan, bare, Ct);

        (keyed.Run.Value, keyed.Depth, keyed.InstanceId).Should().Be(("run_42", 2, "keyed"));
        keyed.Environment.Should().NotBeSameAs(EnvironmentVariables.Empty);
        (fromHost.Run.Value, fromHost.Environment).Should().Be(("run_42", EnvironmentVariables.Empty));
        (unknown.Run.Value, unknown.Depth).Should().Be(("unknown", 0));
        storeless.Run.Value.Should().Be("storeless");
        await FluentActions.Awaiting(() => RunActivation.FromInstanceAsync(null!, artefact, plan, bare, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => RunActivation.FromInstanceAsync(Context("x", null), null!, plan, bare, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => RunActivation.FromInstanceAsync(Context("x", null), artefact, null!, bare, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => RunActivation.FromInstanceAsync(Context("x", null), artefact, plan, null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => FlowFailures.Classify(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FlowPlanCache().Get(null!)).Should().Throw<ArgumentNullException>();
    }
}
