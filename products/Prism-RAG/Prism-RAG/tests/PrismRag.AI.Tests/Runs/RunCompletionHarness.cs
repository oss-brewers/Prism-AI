using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.AI.Tests.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using static PrismRag.AI.Tests.Runs.RunsTesting;

namespace PrismRag.AI.Tests.Runs;

/// <summary>A node factory of the run completion tests: its descriptor, and its executor made from the node and the compiler's services.</summary>
internal abstract class ScriptedNodeFactory(string typeId) : IWorkflowNodeFactory
{
    public virtual NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public abstract ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}

/// <summary>Asks a person for input (<c>prompt</c>, an optional form <c>schema</c>) and writes the reply as <c>answer</c>.</summary>
internal sealed class AskNodeFactory() : ScriptedNodeFactory("ask")
{
    public override NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "ask",
        DisplayName = "Ask",
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
        RequestPorts = [NodeRequestKinds.Input],
        OutputValues = [new NodeValue("answer")],
    };

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            execution.AskAsync(NodeRequestKinds.Input, execution.Inputs, cancellationToken);

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
            new(NodeResult.WithOutputs(new { answer = reply }));
    }
}

/// <summary>Asks a person to approve, and goes on by the port <c>yes</c> or <c>no</c>.</summary>
internal sealed class ConfirmNodeFactory() : ScriptedNodeFactory("confirm")
{
    public override NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "confirm",
        DisplayName = "Confirm",
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
        RequestPorts = [NodeRequestKinds.Approval],
        Outputs = [new NodePort("yes", "activation"), new NodePort("no", "activation")],
    };

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            execution.AskAsync(NodeRequestKinds.Approval, execution.Inputs, cancellationToken);

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
            new(new NodeResult(reply.GetProperty("approved").GetBoolean() ? "yes" : "no"));
    }
}

/// <summary>
/// A node with an effect, counted by its configuration's <c>tag</c>: it notes its idempotency key, and with <c>gate</c>
/// waits, after recording the effect's start and before the effect, until the test releases the tag. A non-repeatable one
/// asks for confirmation when its effect was begun before; on approval it has the effect, on rejection it skips it.
/// </summary>
internal sealed class EffectNodeFactory(string typeId, bool repeatable) : ScriptedNodeFactory(typeId)
{
    private static readonly ConcurrentDictionary<string, (TaskCompletionSource Entered, TaskCompletionSource Released)> _gates = new();

    public static ConcurrentDictionary<string, ConcurrentQueue<string>> Keys { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, int> Effects { get; } = new(StringComparer.Ordinal);

    public override NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
        Repeatable = repeatable,
        OutputValues = [new NodeValue("key", NodeValueTypes.String)],
    };

    public static Task EnteredAsync(string tag) => Gate(tag).Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

    public static void Release(string tag) => Gate(tag).Released.TrySetResult();

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services, repeatable);

    private static (TaskCompletionSource Entered, TaskCompletionSource Released) Gate(string tag) =>
        _gates.GetOrAdd(tag, _ => (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)));

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services, bool repeatable) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var tag = execution.Inputs.GetProperty("tag").GetString()!;
            var key = execution.IdempotencyKey();
            Keys.GetOrAdd(tag, _ => new ConcurrentQueue<string>()).Enqueue(key);
            if (!repeatable && !await execution.BeginEffectAsync(0, cancellationToken))
            {
                return await execution.AskAsync(NodeRequestKinds.Approval, JsonSerializer.SerializeToElement(new { reason = "repeat", key }), cancellationToken);
            }

            if (execution.Inputs.TryGetProperty("gate", out var gate) && gate.ValueKind == JsonValueKind.True)
            {
                var (entered, released) = Gate(tag);
                entered.TrySetResult();
                await released.Task.WaitAsync(cancellationToken);
            }

            return await EffectAsync(execution, tag, key, cancellationToken);
        }

        protected internal override async ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            var tag = execution.Inputs.GetProperty("tag").GetString()!;
            return reply.GetProperty("approved").GetBoolean()
                ? await EffectAsync(execution, tag, execution.IdempotencyKey(), cancellationToken)
                : NodeResult.WithOutputs(new { skipped = true });
        }

        private async ValueTask<NodeResult> EffectAsync(NodeExecution execution, string tag, string key, CancellationToken cancellationToken)
        {
            Effects.AddOrUpdate(tag, 1, (_, count) => count + 1);
            if (!repeatable)
            {
                await execution.CompleteEffectAsync(0, cancellationToken);
            }

            return NodeResult.WithOutputs(new { key });
        }
    }
}

/// <summary>Reports the model tokens its configuration names: <c>{ "input": n, "output": m }</c>.</summary>
internal sealed class UsageNodeFactory() : ScriptedNodeFactory("usage")
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            new(NodeResult.Default with { Usage = new NodeUsage(execution.Inputs.GetProperty("input").GetInt64(), execution.Inputs.GetProperty("output").GetInt64()) });
    }
}

/// <summary>
/// The work of a child run: it reads the run's input (<c>value</c>, <c>fail</c>, <c>wait</c> in milliseconds, <c>hold</c>
/// to wait until cancelled), records which run did it and how many ran at once, by the input's <c>tag</c>.
/// </summary>
internal sealed class ChildWorkNodeFactory() : ScriptedNodeFactory("child-work")
{
    private static readonly ConcurrentDictionary<string, int[]> _running = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, ConcurrentDictionary<RunId, int>> Done { get; } = new(StringComparer.Ordinal);

    public static int MostAtOnce(string tag) => _running.GetOrAdd(tag, _ => new int[2])[1];

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var input = await execution.Context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken);
            var tag = input.GetProperty("tag").GetString()!;
            var counters = _running.GetOrAdd(tag, _ => new int[2]);
            var now = Interlocked.Increment(ref counters[0]);
            int most;
            do
            {
                most = Volatile.Read(ref counters[1]);
            }
            while (now > most && Interlocked.CompareExchange(ref counters[1], now, most) != most);

            try
            {
                if (input.TryGetProperty("hold", out var hold) && hold.ValueKind == JsonValueKind.True)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                await Task.Delay(input.TryGetProperty("wait", out var wait) ? wait.GetInt32() : 0, cancellationToken);
                if (input.TryGetProperty("fail", out var fail) && fail.ValueKind == JsonValueKind.True)
                {
                    throw new InvalidOperationException($"The child of value {input.GetProperty("value")} was told to fail.");
                }

                Done.GetOrAdd(tag, _ => new ConcurrentDictionary<RunId, int>())[execution.Run!.Run] = input.GetProperty("value").GetInt32();
                return NodeResult.Default;
            }
            finally
            {
                Interlocked.Decrement(ref counters[0]);
            }
        }
    }
}

/// <summary>The agent definitions of a test, by id.</summary>
internal sealed class AgentDefinitions : IRunDefinitionSource
{
    private readonly ConcurrentDictionary<string, CanvasDocument> _documents = new(StringComparer.Ordinal);

    public RunKind Kind => RunKind.Agent;

    public WorkflowRef Add(string id, CanvasDocument document)
    {
        _documents[id] = document;
        return new WorkflowRef(id, CanvasSerializer.DefinitionHash(document), RunKind.Agent);
    }

    public ValueTask<CanvasDocument?> FindAsync(WorkflowRef workflow, WorkspaceId workspace, CancellationToken cancellationToken) =>
        new(_documents.GetValueOrDefault(workflow.DefinitionId));
}

/// <summary>Replicas with the run service over the built-in host, the agent stubs and the run completion nodes.</summary>
internal sealed class AgentHarness : IAsyncDisposable
{
    private readonly List<RunsReplica> _replicas = [];

    private AgentHarness(string database, FakeTimeProvider clock, StubLog log, AgentDefinitions definitions, Action<IServiceCollection>? configure, ReplicaOptions options)
    {
        Database = database;
        Clock = clock;
        Log = log;
        Definitions = definitions;
        Configure = configure;
        Options = options;
    }

    public string Database { get; }

    public FakeTimeProvider Clock { get; }

    public StubLog Log { get; }

    public AgentDefinitions Definitions { get; }

    public RunsReplica Replica => _replicas[^1];

    public IWorkflowRunService Runs => Replica.Runs;

    private Action<IServiceCollection>? Configure { get; }

    private ReplicaOptions Options { get; }

    public static async Task<AgentHarness> CreateAsync(Action<IServiceCollection>? configure = null, ReplicaOptions? options = null)
    {
        var database = await RunsServer.CreateDatabaseAsync(Cancellation);
        var harness = new AgentHarness(database, new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero)), new StubLog(), new AgentDefinitions(), configure, options ?? new ReplicaOptions());
        await harness.AddReplicaAsync("first");
        return harness;
    }

    /// <summary>Starts another replica on the same database; it becomes <see cref="Replica"/>.</summary>
    public async Task<RunsReplica> AddReplicaAsync(string name)
    {
        var replica = await RunsReplica.StartAsync(Database, Clock, name, Options with
        {
            Configure = services =>
            {
                foreach (var factory in Stubs.Catalog(Log).Factories)
                {
                    services.AddSingleton(factory);
                }

                services.AddSingleton<IWorkflowNodeFactory>(new AskNodeFactory());
                services.AddSingleton<IWorkflowNodeFactory>(new ConfirmNodeFactory());
                services.AddSingleton<IWorkflowNodeFactory>(new EffectNodeFactory("effect", repeatable: true));
                services.AddSingleton<IWorkflowNodeFactory>(new EffectNodeFactory("send", repeatable: false));
                services.AddSingleton<IWorkflowNodeFactory>(new UsageNodeFactory());
                services.AddSingleton<IWorkflowNodeFactory>(new ChildWorkNodeFactory());
                services.AddSingleton<IRunDefinitionSource>(Definitions);
                Configure?.Invoke(services);
            },
        });
        _replicas.Add(replica);
        return replica;
    }

    /// <summary>Stops a replica as a process stops: cleanly, its runs at rest.</summary>
    public async Task StopAsync(RunsReplica replica)
    {
        _replicas.Remove(replica);
        await replica.DisposeAsync();
    }

    /// <summary>A request to run an agent canvas.</summary>
    public RunRequest Agent(WorkspaceId workspace, string id, string nodes, string edges, object? input = null) =>
        new(workspace, Definitions.Add(id, Stubs.Agent(nodes, edges)), JsonSerializer.SerializeToElement(input ?? new { }));

    public Task<object?> ColumnAsync(RunId run, string column) =>
        RunsServer.ScalarAsync(Database, $"SELECT {column}::text FROM runs WHERE id = @run", ("run", run.Value));

    public Task UntilStatusAsync(RunId run, string status) =>
        Eventually.BecomesTrueAsync(async () => (string?)await ColumnAsync(run, "status") == status, $"the run becomes {status}", cancellationToken: Cancellation);

    public async ValueTask DisposeAsync()
    {
        foreach (var replica in _replicas)
        {
            await replica.DisposeAsync();
        }
    }
}
