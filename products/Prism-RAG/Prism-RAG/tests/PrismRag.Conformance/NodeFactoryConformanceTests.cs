using PrismRag.Abstractions.Common;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Testing.Plugins;

namespace PrismRag.Conformance;

/// <summary>The fixture of <c>TCK-NODE</c>: one node factory, settings it takes and refuses, and what its executor needs to run.</summary>
public abstract class NodeFactoryFixture : ConformanceFixture
{
    /// <summary>The factory under test.</summary>
    public abstract IWorkflowNodeFactory Factory { get; }

    /// <summary>Settings the factory takes, with which its executor runs to its end.</summary>
    public abstract JsonElement ValidConfig { get; }

    /// <summary>Settings the node's schema refuses, or null when every object is valid.</summary>
    public virtual JsonElement? InvalidConfig => null;

    /// <summary>The services the executor is built with.</summary>
    public abstract IServiceProvider Services { get; }

    /// <summary>The workflow state the node finds when it runs, by scope and key: what the nodes before it would have left.</summary>
    public virtual IReadOnlyDictionary<(string Scope, string Key), JsonElement> InitialState { get; } = new Dictionary<(string Scope, string Key), JsonElement>();

    /// <summary>Runs work as the node would be run: in the workspace scope of a run, for one.</summary>
    public virtual Task<T> InScopeAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work();
    }
}

/// <summary>
/// <c>TCK-NODE</c> (design document 03, section 10): what every workflow node factory must do. Its descriptor names a
/// type, a display name and an object schema; settings the schema takes are valid and settings it refuses are refused
/// with a message; its executor has the id it is given and handles the activation a canvas sends it; and it runs to its
/// end inside a checkpointed workflow, from which a run resumes without running it again.
/// </summary>
/// <typeparam name="TFixture">The fixture of the factory.</typeparam>
public abstract class NodeFactoryConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : NodeFactoryFixture
{
    private NodeDescriptor Descriptor => Fixture.Factory.Descriptor;

    [Fact]
    public void Descriptor__names_a_type_and_a_display_name__with_a_schema_of_an_object()
    {
        Descriptor.TypeId.Should().NotBeNullOrWhiteSpace();
        Descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
        Descriptor.ConfigSchema.Root.GetProperty("type").GetString().Should().Be("object");
    }

    [Fact]
    public void Settings__the_schema_takes__are_valid__and_settings_it_refuses__are_refused_with_a_message()
    {
        JsonSchemaCheck(Fixture.ValidConfig).Should().BeEmpty();
        Fixture.Factory.Validate(Definition(Fixture.ValidConfig), Graph(Fixture.ValidConfig)).IsValid.Should().BeTrue();
        if (Fixture.InvalidConfig is { } invalid)
        {
            JsonSchemaCheck(invalid).Should().NotBeEmpty().And.OnlyContain(message => !string.IsNullOrWhiteSpace(message));
        }
    }

    [Fact]
    public void Executor__has_the_id_it_is_given()
    {
        var binding = Fixture.Factory.CreateExecutor(Definition(Fixture.ValidConfig), new KitBuildContext(ExecutorId, Graph(Fixture.ValidConfig), Fixture.Services));

        binding.Id.Should().Be(ExecutorId);
    }

    [Fact]
    public async Task Executor__runs_to_its_end_in_a_checkpointed_workflow__and_a_resume_does_not_run_it_again()
    {
        var store = new InMemoryCheckpointStore();
        var reached = new ConcurrentQueue<string>();
        var session = Guid.CreateVersion7().ToString("N");

        var (events, checkpoint) = await Fixture.InScopeAsync(async () =>
        {
            var found = new List<WorkflowEvent>();
            CheckpointInfo? last = null;
            var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store));
            await using var run = await environment.RunStreamingAsync(Build(reached), "start", session, Cancellation);
            await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
            {
                found.Add(workflowEvent);
                last = workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved } ? saved : last;
            }

            return (found, last!);
        });

        events.OfType<ExecutorFailedEvent>().Should().BeEmpty();
        events.OfType<WorkflowErrorEvent>().Should().BeEmpty();
        reached.Should().ContainSingle("the node activated what comes after it").Which.Should().Be("end");
        store.Count.Should().BePositive();

        var resumed = await Fixture.InScopeAsync(async () =>
        {
            var again = new ConcurrentQueue<string>();
            var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store));
            await using var run = await environment.ResumeStreamingAsync(Build(again), checkpoint, Cancellation);
            var invoked = new List<string>();
            await foreach (var workflowEvent in run.WatchStreamAsync(Cancellation))
            {
                if (workflowEvent is ExecutorInvokedEvent { ExecutorId: { } id })
                {
                    invoked.Add(id);
                }
            }

            return invoked;
        });

        resumed.Should().NotContain(ExecutorId, "the node finished before the last checkpoint");
    }

    private string ExecutorId => $"{Descriptor.TypeId}:node";

    private IReadOnlyList<string> JsonSchemaCheck(JsonElement config) => JsonSchemaChecker.Check(Descriptor.ConfigSchema.Root, config);

    private static NodeDefinition Definition(JsonElement config) => new("node", "under-test", config);

    private static GraphValidationContext Graph(JsonElement config) => new(NodeCategory.Shared, [Definition(config)], []);

    private Workflow Build(ConcurrentQueue<string> reached)
    {
        ExecutorBinding start = new StartExecutor(Fixture.InitialState);
        var node = Fixture.Factory.CreateExecutor(Definition(Fixture.ValidConfig), new KitBuildContext(ExecutorId, Graph(Fixture.ValidConfig), Fixture.Services));
        ExecutorBinding end = new EndExecutor(reached);
        return new WorkflowBuilder(start).AddEdge(start, node).AddEdge(node, end).Build();
    }

    // Leaves the state the node expects, then activates it as a canvas would.
    private sealed class StartExecutor(IReadOnlyDictionary<(string Scope, string Key), JsonElement> state) : Executor<string>("kit:start")
    {
        public override async ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            foreach (var ((scope, key), value) in state)
            {
                await context.QueueStateUpdateAsync(key, value, scope, cancellationToken).ConfigureAwait(false);
            }

            await context.SendMessageAsync(new NodeActivation(string.Empty, "out", 0), targetId: null, cancellationToken).ConfigureAwait(false);
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
            base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
    }

    // Records that the node activated what comes after it.
    private sealed class EndExecutor(ConcurrentQueue<string> reached) : Executor<NodeActivation>("kit:end")
    {
        public override ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            reached.Enqueue("end");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class KitBuildContext(string executorId, GraphValidationContext graph, IServiceProvider services) : NodeBuildContext
    {
        public override SharedKernel.Ids.WorkspaceId Workspace { get; } = SharedKernel.Ids.WorkspaceId.New();

        public override string ExecutorId => executorId;

        public override GraphValidationContext Graph => graph;

        public override IServiceProvider Services => services;
    }
}
