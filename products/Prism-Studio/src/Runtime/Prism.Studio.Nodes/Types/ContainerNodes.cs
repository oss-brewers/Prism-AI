using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Types;

/// <summary>What the container nodes share: their settings read inside their bodies, and the state their own executors keep.</summary>
internal static class Containers
{
    /// <summary>A configuration without the settings that only the body reads, which the container's own executor must not resolve.</summary>
    public static NodeDefinition Outside(NodeDefinition node, IReadOnlyCollection<string> bodySettings)
    {
        if (node.Config.ValueKind != JsonValueKind.Object)
        {
            return node;
        }

        var config = new JsonObject();
        foreach (var property in node.Config.EnumerateObject().Where(property => !bodySettings.Contains(property.Name)))
        {
            config[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        }

        return node with { Config = JsonSerializer.SerializeToElement(config) };
    }

    /// <summary>The place of the container's body: the container's own, with the body's scope.</summary>
    public static CanvasNodePlacement? Inside(IServiceProvider services, CanvasNode container, string? scope)
    {
        if (services.GetService(typeof(CanvasNodePlacement)) is not CanvasNodePlacement outside)
        {
            return null;
        }

        return scope switch
        {
            VariableScopes.Loop => outside with { NodeId = container.Id, LoopNodeId = container.Id },
            VariableScopes.Item => outside with { NodeId = container.Id, ItemNodeId = container.Id },
            _ => outside with { NodeId = container.Id },
        };
    }

    /// <summary>The variables and references of an executor the container compiler adds, for one message.</summary>
    public static (VariableStore Variables, ReferenceResolver References) Resolver(IWorkflowContext context, IServiceProvider services, CanvasNodePlacement? placement)
    {
        var run = services.GetService(typeof(RunActivationContext)) as RunActivationContext;
        var variables = new VariableStore(context, services.GetService(typeof(IRunBlobStore)) as IRunBlobStore, run);
        return (variables, new ReferenceResolver(variables, run?.Environment ?? EnvironmentVariables.Empty, placement, services.GetService(typeof(TemplateRenderer)) as TemplateRenderer ?? new TemplateRenderer()));
    }

    /// <summary>The named values of the container's <c>outputs</c>, resolved inside its body.</summary>
    public static async ValueTask<JsonElement> OutputsAsync(CanvasNode container, ReferenceResolver references, CancellationToken cancellationToken)
    {
        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in ItemOutputExecutor.Outputs(container.Config))
        {
            outputs[name] = await references.ResolveValueAsync(value, cancellationToken).ConfigureAwait(false);
        }

        return JsonSerializer.SerializeToElement(outputs);
    }

    /// <summary>The schema of a container's <c>outputs</c>: each a name and a value that may reference the body's nodes.</summary>
    public const string OutputsSchema = """
        "outputs":{"type":"array","title":"Outputs","items":{"type":"object","properties":{"name":{"type":"string"},"value":{}},"required":["name"]}}
        """;
}

/// <summary>
/// Loop (FR-AGT-018): runs its body again and again, in the same graph, until its condition is met or its maximum count
/// is reached. Its variables are set at the head, from the values given or the empty value of their type, with
/// <c>index</c>, the round from 0; nodes of the body read them as <c>loop.&lt;name&gt;</c> and the Variable assigner
/// changes them. When it ends it writes its variables and <c>count</c>, the rounds it ran.
/// </summary>
public sealed class LoopNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The type's id.</summary>
    public const string TypeIdValue = "loop";

    /// <summary>The loop variable that holds the round.</summary>
    public const string IndexVariable = "index";

    /// <summary>The port the head starts the body on.</summary>
    public const string BodyPort = "loop:body";

    /// <summary>The port the tail starts the next round on.</summary>
    public const string NextPort = "loop:next";

    /// <summary>The settings read inside the body: the condition, which reads the loop's variables after each round.</summary>
    public static IReadOnlyCollection<string> BodySettings { get; } = ["until"];


    /// <summary>The loop variables a configuration declares: a name, a type and the value to start from.</summary>
    public static IReadOnlyList<(string Name, string? Type, JsonElement? Value)> Variables(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("variables", out var items) && items.ValueKind == JsonValueKind.Array
            ? [.. items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => ((Text(item, "name") ?? string.Empty).Trim(), Text(item, "type"), item.TryGetProperty("value", out var value) ? value : (JsonElement?)null))]
            : [];

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Head(executorId, Containers.Outside(node, BodySettings), services);

    // The head: sets the loop's variables and its round, then starts the body.
    private sealed class Head(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var scope = VariableScopes.LoopOf(NodeId);
            foreach (var (name, type, value) in Variables(execution.Inputs))
            {
                await execution.Variables.SetAsync(scope, name, value is { ValueKind: not JsonValueKind.Undefined } given ? given : VariableStore.DefaultOf(type), cancellationToken).ConfigureAwait(false);
            }

            await execution.Variables.SetAsync(scope, IndexVariable, JsonSerializer.SerializeToElement(0), cancellationToken).ConfigureAwait(false);
            return new NodeResult(BodyPort);
        }
    }
}

/// <summary>
/// Compiles a Loop (design document 04, section 5.3): the body is bound into the same graph; the head starts it, and a
/// tail that every last node of the body leads to evaluates the condition and the count, and either starts the body again
/// (a conditional back edge) or leaves the loop on its default port with its outputs written.
/// </summary>
public sealed class LoopContainerCompiler : IContainerNodeCompiler
{
    /// <inheritdoc />
    public string TypeId => LoopNodeFactory.TypeIdValue;

    /// <inheritdoc />
    public IReadOnlyCollection<string> BodySettings => LoopNodeFactory.BodySettings;

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var body = compilation.BindBody();
        var tail = compilation.Attach(new Tail(compilation.ExecutorIdFor("tail"), compilation.Node, compilation.Services, Containers.Inside(compilation.Services, compilation.Node, VariableScopes.Loop)));
        compilation.Builder.BindExecutor(tail);
        compilation.Builder.AddEdge<NodeActivation>(compilation.Executor, body.Entry, activation => activation?.Port == LoopNodeFactory.BodyPort);
        foreach (var last in body.Exits)
        {
            compilation.Builder.AddEdge<NodeActivation>(last, tail, Activations.Ends);
        }

        compilation.Builder.AddEdge<NodeActivation>(tail, body.Entry, activation => activation?.Port == LoopNodeFactory.NextPort);
        return new ContainerBinding(compilation.Executor, tail);
    }

    // The tail: after each round, the condition and the count decide whether the loop goes round again.
    private sealed class Tail(string id, CanvasNode loop, IServiceProvider services, CanvasNodePlacement? placement) : Executor<NodeActivation>(id), IResettableExecutor
    {
        /// <summary>Ready for another run: it keeps nothing of a run but in the workflow's state.</summary>
        public ValueTask ResetAsync() => ValueTask.CompletedTask;

        private readonly int _maximum = loop.Config.ValueKind == JsonValueKind.Object && loop.Config.TryGetProperty("maxCount", out var most) && most.TryGetInt32(out var count) ? Math.Clamp(count, 1, 100) : 10;

        public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(context);
            var (variables, references) = Containers.Resolver(context, services, placement);
            var scope = VariableScopes.LoopOf(loop.Id);
            var index = await variables.GetAsync(scope, LoopNodeFactory.IndexVariable, cancellationToken).ConfigureAwait(false) is { ValueKind: JsonValueKind.Number } round ? round.GetInt32() : 0;
            var rounds = index + 1;
            var done = rounds >= _maximum;
            if (!done && loop.Config.ValueKind == JsonValueKind.Object && loop.Config.TryGetProperty("until", out var until))
            {
                done = await FlowRules.HoldsAsync(until, references, cancellationToken).ConfigureAwait(false);
            }

            if (!done)
            {
                await variables.SetAsync(scope, LoopNodeFactory.IndexVariable, JsonSerializer.SerializeToElement(rounds), cancellationToken).ConfigureAwait(false);
                await context.SendMessageAsync(new NodeActivation(loop.Id, LoopNodeFactory.NextPort, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
                return;
            }

            var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["count"] = JsonSerializer.SerializeToElement(rounds) };
            foreach (var (name, _, _) in LoopNodeFactory.Variables(loop.Config))
            {
                outputs[name] = await variables.GetAsync(scope, name, cancellationToken).ConfigureAwait(false) ?? JsonSerializer.SerializeToElement<object?>(null);
            }

            await variables.SetOutputsAsync(loop.Id, JsonSerializer.SerializeToElement(outputs), cancellationToken).ConfigureAwait(false);
            await context.SendMessageAsync(new NodeActivation(loop.Id, CanvasEdge.DefaultPort, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
    }
}

/// <summary>
/// Iteration (FR-AGT-017): runs its body once for each item of an array, each as a child run of its own, at most
/// <c>parallelism</c> at once (0 and 1 one after another). The body reads the item as <c>{{item}}</c> (a field of it as
/// <c>{{item.&lt;field&gt;}}</c>) and the parent's system and conversation variables and node outputs. Each of the node's <c>outputs</c> is an array of what
/// each item's body gave, in the items' order. A failed item fails the node, or with <c>onItemError</c> set to
/// <c>skip</c> gives null and is listed in <c>errors</c>. In a run that is a workflow instance the items park the run as a subflow does (T7.3; L05,
/// section 4.1): the node starts the first items' child instances, each with the key <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;/&lt;index&gt;</c>, and
/// waits on its port <c>wait:&lt;node&gt;</c> without a lease; each time the runtime answers that some have ended, it keeps their results in the
/// workflow's state, starts the next items and waits again, until every item has ended. Once an item has failed and the node fails on it, no further
/// item starts; those running are waited for, and the node fails with the first failed item. A replayed step starts no item twice. A run that is no
/// workflow instance waits for its items within the step, through the host's <see cref="IChildRunCoordinator"/>.
/// </summary>
public sealed class IterationNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The type's id.</summary>
    public const string TypeIdValue = "iteration";

    /// <summary>The most items that run at once.</summary>
    public const int MaximumConcurrency = 16;

    /// <summary>The code of items that are not an array.</summary>
    public const string ItemsInvalidCode = "iteration.items_invalid";

    /// <summary>The code of an item that failed, which fails the node.</summary>
    public const string ItemFailedCode = "iteration.item_failed";

    /// <summary>The settings read inside the body.</summary>
    public static IReadOnlyCollection<string> BodySettings { get; } = ["outputs"];

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>The node's outputs from the items' results, in their order: each output an array, and the failed items.</summary>
    public static JsonElement Collect(IReadOnlyList<string> names, IReadOnlyList<ChildRunResult> results)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(results);
        var columns = names.ToDictionary(name => name, _ => new List<JsonElement?>(), StringComparer.Ordinal);
        var errors = new List<object>();
        foreach (var result in results.OrderBy(result => result.Index))
        {
            var values = result.Succeeded && result.Outputs.ValueKind == JsonValueKind.Array && result.Outputs.GetArrayLength() > 0 && result.Outputs[0].ValueKind == JsonValueKind.Object ? result.Outputs[0] : (JsonElement?)null;
            foreach (var name in names)
            {
                columns[name].Add(values is { } found && found.TryGetProperty(name, out var value) ? value : null);
            }

            if (!result.Succeeded)
            {
                errors.Add(new { index = result.Index, status = result.Status.ToString(), error = result.Error });
            }
        }

        var outputs = columns.ToDictionary(column => column.Key, column => (object)column.Value, StringComparer.Ordinal);
        outputs["errors"] = errors;
        return JsonSerializer.SerializeToElement(outputs);
    }

    private sealed class Executor : NodeExecutor
    {
        // The scope, in the workflow's state under the node's id, of the progress of the items of a parked iteration.
        private const string ProgressScope = "iteration";

        private static readonly JsonSerializerOptions _progressOptions = new(JsonSerializerDefaults.Web);

        private readonly NodeDefinition _node;
        private readonly IServiceProvider _services;

        public Executor(string executorId, NodeDefinition node, IServiceProvider services)
            : base(executorId, Containers.Outside(node, BodySettings), services)
        {
            _node = node;
            _services = services;
        }

        private IReadOnlyList<string> Names => [.. ItemOutputExecutor.Outputs(_node.Config).Select(output => output.Name)];

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            if (!execution.Inputs.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                throw new NodeFailedException(ItemsInvalidCode, "The items to iterate over are not an array.");
            }

            if (items.GetArrayLength() == 0)
            {
                return NodeResult.WithOutputs(Collect(Names, []));
            }

            var run = execution.Run ?? throw new NodeFailedException(NodeCodes.Unavailable, "An Iteration runs its items as child runs, which only a run has.");
            var concurrency = Math.Clamp(NodeCodes.Integer(execution.Inputs, "parallelism", 1), 0, MaximumConcurrency);
            var policy = Text(execution.Inputs, "onItemError") == "skip" ? ChildFailurePolicy.CollectError : ChildFailurePolicy.FailParent;
            if (run.InstanceId is { Length: > 0 } && _services.GetService<ISubflowLauncher>() is { } launcher)
            {
                var progress = new Progress
                {
                    Step = execution.Step,
                    Concurrency = Math.Max(1, concurrency),
                    Skip = policy == ChildFailurePolicy.CollectError,
                    Items = [.. items.EnumerateArray().Select(item => item.Clone())],
                    Variables = await SnapshotAsync(execution, cancellationToken).ConfigureAwait(false),
                };
                return await AdvanceAsync(execution, run, launcher, progress, cancellationToken).ConfigureAwait(false);
            }

            // A run that is no workflow instance cannot park: its items are waited for within the step.
            var children = _services.GetService<IChildRunCoordinator>() ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host cannot start child runs.");
            var workflow = ItemBodies.Of(run, NodeId);
            var variables = await SnapshotAsync(execution, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<ChildRunResult> results;
            try
            {
                results = await children.RunAsync(
                    run,
                    NodeId,
                    [.. items.EnumerateArray().Select((item, index) => new ChildRun(workflow, new ItemBodyInput(item.Clone(), index) { Variables = variables }.ToJson()))],
                    new ChildRunOptions(concurrency, policy) { Step = execution.Step },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (ChildRunFailedException failed)
            {
                throw new NodeFailedException(ItemFailedCode, $"The item {failed.Child?.Index} failed: its run ended {failed.Child?.Status}.");
            }

            return NodeResult.WithOutputs(Collect(Names, results));
        }

        // The runtime's answer that some of the items' children have ended: their results are kept, and the next items start.
        protected internal override async ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            var stored = await execution.Context.ReadStateAsync<JsonElement>(NodeId, ProgressScope, cancellationToken).ConfigureAwait(false);
            if (stored.ValueKind != JsonValueKind.Object || execution.Run is not { InstanceId.Length: > 0 } run || _services.GetService<ISubflowLauncher>() is not { } launcher)
            {
                throw new NodeFailedException(NodeCodes.Unavailable, $"The Iteration '{NodeId}' was answered, but it does not wait for items in this run.");
            }

            var progress = stored.Deserialize<Progress>(_progressOptions)!;
            IEnumerable<JsonElement> ended = reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("ended", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
            foreach (var child in ended)
            {
                if (NodeWaits.Text(child, "instance") is { } instance && progress.Running.Remove(instance, out var index))
                {
                    progress.Ended.Add(ItemEnd.Of(index, child));
                }
            }

            return await AdvanceAsync(execution, run, launcher, progress, cancellationToken).ConfigureAwait(false);
        }

        // Starts items while fewer than the parallelism run (none once an item failed that fails the node), and waits for those running; with none
        // running, every item has ended and the node gives its outputs.
        private async ValueTask<NodeResult> AdvanceAsync(NodeExecution execution, RunActivationContext run, ISubflowLauncher launcher, Progress progress, CancellationToken cancellationToken)
        {
            var workflow = ItemBodies.Of(run, NodeId);
            var parent = new FlowParent(run.Run.Value, run.InstanceId!, NodeId);
            while (progress.Running.Count < progress.Concurrency && progress.Next < progress.Items.Count && (progress.Skip || progress.Ended.TrueForAll(end => end.Status == ChildRunStatus.Completed)))
            {
                var index = progress.Next++;
                var input = new ItemBodyInput(progress.Items[index], index) { Variables = progress.Variables, Parent = parent }.ToJson();
                try
                {
                    progress.Running[await launcher.StartAsync(run, workflow, input, NodeWaits.ChildKey(run.Run, NodeId, progress.Step, index), cancellationToken).ConfigureAwait(false)] = index;
                }
                catch (NodeFailedException refused)
                {
                    progress.Ended.Add(new ItemEnd(index, ChildRunStatus.Failed, null, $"The child did not start: {refused.Message}"));
                }
            }

            if (progress.Running.Count > 0)
            {
                await execution.Context.QueueStateUpdateAsync(NodeId, JsonSerializer.SerializeToElement(progress, _progressOptions), ProgressScope, cancellationToken).ConfigureAwait(false);
                return await execution.AskAsync(NodeRequestKinds.Wait, JsonSerializer.SerializeToElement(new { wait = NodeWaits.Children, instances = progress.Running.Keys.Order(StringComparer.Ordinal).ToArray() }),
                    cancellationToken).ConfigureAwait(false);
            }

            await execution.Context.QueueStateUpdateAsync(NodeId, JsonSerializer.SerializeToElement<object?>(null), ProgressScope, cancellationToken).ConfigureAwait(false);
            var results = progress.Ended.Select(end => end.ToResult()).ToList();
            if (!progress.Skip && results.Where(result => !result.Succeeded).MinBy(result => result.Index) is { } failed)
            {
                throw new NodeFailedException(ItemFailedCode, $"The item {failed.Index} failed: its run ended {failed.Status}.");
            }

            return NodeResult.WithOutputs(Collect(Names, results));
        }

        // What the items' bodies may read of the parent: its system and conversation variables and the outputs of its nodes.
        private async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>>> SnapshotAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var placement = _services.GetService<CanvasNodePlacement>();
            var scopes = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal);
            async Task<IReadOnlyDictionary<string, JsonElement>> ReadAsync(string scope, IEnumerable<string> keys)
            {
                var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var key in keys)
                {
                    if (await execution.Variables.GetAsync(scope, key, cancellationToken).ConfigureAwait(false) is { } value)
                    {
                        values[key] = value;
                    }
                }

                return values;
            }

            scopes[VariableScopes.System] = await ReadAsync(VariableScopes.System, VariableScopes.SystemVariables.Keys).ConfigureAwait(false);
            if (placement is not null)
            {
                scopes[VariableScopes.Conversation] = await ReadAsync(VariableScopes.Conversation, placement.Document.Variables.Conversation.Select(variable => variable.Key)).ConfigureAwait(false);
                scopes[VariableScopes.Nodes] = await ReadAsync(VariableScopes.Nodes, NodeIds(placement.Document.Graph)).ConfigureAwait(false);
            }

            return scopes;
        }

        // The nodes of a graph and of its bodies, but for this node's own body.
        private IEnumerable<string> NodeIds(CanvasGraph graph) =>
            graph.Nodes.SelectMany(node => node.Body is { } body && node.Id != NodeId ? [node.Id, .. NodeIds(body)] : new[] { node.Id });
    }

    // Where a parked iteration is: its step, how many items run at once and whether a failed one is skipped, the items and what their bodies may read,
    // the next item to start, the children running (instance to index) and the items that ended.
    private sealed class Progress
    {
        public int Step { get; set; }

        public int Concurrency { get; set; }

        public bool Skip { get; set; }

        public List<JsonElement> Items { get; set; } = [];

        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> Variables { get; set; } = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>();

        public int Next { get; set; }

        public Dictionary<string, int> Running { get; set; } = new(StringComparer.Ordinal);

        public List<ItemEnd> Ended { get; set; } = [];
    }

    // How an item's child ended, with the outputs its body yielded.
    private sealed record ItemEnd(int Index, ChildRunStatus Status, JsonElement? Outputs, string? Error)
    {
        // An item from the runtime's answer for its child: { status, result, reason }.
        public static ItemEnd Of(int index, JsonElement child)
        {
            var reason = NodeWaits.Text(child, "reason");
            return NodeWaits.Text(child, "status") switch
            {
                "Completed" => new ItemEnd(index, ChildRunStatus.Completed, OutputsOf(child.TryGetProperty("result", out var result) ? result : default), null),
                "Cancelled" => new ItemEnd(index, ChildRunStatus.Cancelled, null, reason),
                var status => new ItemEnd(index, ChildRunStatus.Failed, null, reason ?? status ?? nameof(ChildRunStatus.Failed)),
            };
        }

        public ChildRunResult ToResult() => new(Index, Status, Outputs ?? default) { Error = Error };

        // A child's result as the outputs its body yielded, in a list.
        private static JsonElement OutputsOf(JsonElement result) => result.ValueKind switch
        {
            JsonValueKind.Array => result.Clone(),
            JsonValueKind.Undefined or JsonValueKind.Null => JsonSerializer.SerializeToElement(new[] { Prism.Studio.Plans.PlanJson.EmptyObject }),
            _ => JsonSerializer.SerializeToElement(new[] { result }),
        };
    }
}

/// <summary>
/// Compiles an Iteration (design document 04, section 5.3): the node's own executor runs the items; the body is compiled
/// as a workflow of its own by the run service, for each item's child run.
/// </summary>
public sealed class IterationContainerCompiler : IContainerNodeCompiler
{
    /// <inheritdoc />
    public string TypeId => IterationNodeFactory.TypeIdValue;

    /// <inheritdoc />
    public IReadOnlyCollection<string> BodySettings => IterationNodeFactory.BodySettings;

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        return new ContainerBinding(compilation.Executor, compilation.Executor);
    }
}

/// <summary>
/// Parallel (FR-AGT-019): starts each branch of its body at once; when every branch has come to an end it writes its
/// <c>outputs</c>, each a name and a value that may reference any branch's nodes, and goes on. A branch that ends on its
/// error port applies the Parallel's own error policy: the run fails, the node's <c>error</c> port is taken, or its
/// default outputs are written.
/// </summary>
public sealed class ParallelNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The type's id.</summary>
    public const string TypeIdValue = "parallel";

    /// <summary>The port the head starts the branches on.</summary>
    public const string BranchesPort = "parallel:branches";

    /// <summary>The code of a branch that failed when the Parallel's error policy fails the run.</summary>
    public const string BranchFailedCode = "parallel.branch_failed";

    /// <summary>The settings read when the branches are done.</summary>
    public static IReadOnlyCollection<string> BodySettings { get; } = ["outputs"];

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Head(executorId, Containers.Outside(node, BodySettings), services);

    private sealed class Head(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) => new(new NodeResult(BranchesPort));
    }
}

/// <summary>
/// Compiles a Parallel (design document 04, section 5.3): an edge from the head to each branch's entry, and from every
/// last node of a branch to a join that waits until each branch has come to an end. The join counts branches, not
/// messages, because a branch may end in more than one node of which only one runs.
/// </summary>
public sealed class ParallelContainerCompiler : IContainerNodeCompiler
{
    /// <inheritdoc />
    public string TypeId => ParallelNodeFactory.TypeIdValue;

    /// <inheritdoc />
    public bool HasBranches => true;

    /// <inheritdoc />
    public IReadOnlyCollection<string> BodySettings => ParallelNodeFactory.BodySettings;

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var body = compilation.BindBody();
        var graph = compilation.Node.Body!;
        var entries = FlowWiring.Entries(graph);
        var branchesOf = body.ExitNodeIds.ToDictionary(
            exit => exit,
            exit => (IReadOnlyList<int>)[.. entries.Select((entry, index) => (entry, index)).Where(branch => Reaches(branch.entry, exit, graph)).Select(branch => branch.index)],
            StringComparer.Ordinal);
        var join = compilation.Attach(new Join(compilation.ExecutorIdFor("join"), compilation.Node, entries.Count, branchesOf, compilation.Services, Containers.Inside(compilation.Services, compilation.Node, scope: null)));
        compilation.Builder.BindExecutor(join);
        foreach (var entry in body.Entries)
        {
            compilation.Builder.AddEdge<NodeActivation>(compilation.Executor, entry, activation => activation?.Port == ParallelNodeFactory.BranchesPort);
        }

        foreach (var last in body.Exits)
        {
            compilation.Builder.AddEdge<NodeActivation>(last, join, Activations.Ends);
        }

        return new ContainerBinding(compilation.Executor, join);
    }

    private static bool Reaches(string from, string to, CanvasGraph graph)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { from };
        var waiting = new Queue<string>([from]);
        while (waiting.TryDequeue(out var current))
        {
            if (current == to)
            {
                return true;
            }

            foreach (var edge in graph.Edges.Where(edge => edge.From == current && seen.Add(edge.To)))
            {
                waiting.Enqueue(edge.To);
            }
        }

        return false;
    }

    // The join: marks the branches each last node ends; when all are done (with waitFor first, when the first ends well), applies
    // the error policy or writes the outputs.
    private sealed class Join(string id, CanvasNode parallel, int branches, IReadOnlyDictionary<string, IReadOnlyList<int>> branchesOf, IServiceProvider services, CanvasNodePlacement? placement) : Executor<NodeActivation>(id), IResettableExecutor
    {
        /// <summary>Ready for another run: it keeps nothing of a run but in the workflow's state.</summary>
        public ValueTask ResetAsync() => ValueTask.CompletedTask;

        private const string StateScope = "parallel";

        private readonly ErrorPolicy _policy = ErrorPolicy.FromConfig(parallel.Config);

        private readonly bool _first = parallel.Config.ValueKind == JsonValueKind.Object && parallel.Config.TryGetProperty("waitFor", out var wait) && wait.ValueKind == JsonValueKind.String && wait.GetString() == "first";

        public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(context);
            var stored = await context.ReadStateAsync<JsonElement>(parallel.Id, StateScope, cancellationToken).ConfigureAwait(false);
            var done = stored.ValueKind == JsonValueKind.Object && stored.TryGetProperty("done", out var list) ? list.EnumerateArray().Select(item => item.GetInt32()).ToHashSet() : [];
            var failed = stored.ValueKind == JsonValueKind.Object && stored.TryGetProperty("failed", out var flag) && flag.GetBoolean();
            var went = stored.ValueKind == JsonValueKind.Object && stored.TryGetProperty("went", out var gone) && gone.GetBoolean();
            done.UnionWith(branchesOf.GetValueOrDefault(message.FromNodeId, []));
            failed |= message.Port == ErrorPolicy.ErrorPort;
            var complete = done.Count >= branches;

            // With waitFor first the Parallel goes on when the first branch ends well, once; the rest end without it.
            var go = _first ? !went && (message.Port != ErrorPolicy.ErrorPort || complete) : complete;

            // Once complete, the state starts over, so that a Parallel inside a Loop joins its branches again each round.
            await context.QueueStateUpdateAsync(parallel.Id, JsonSerializer.SerializeToElement(complete ? new { done = Array.Empty<int>(), failed = false, went = false } : new { done = done.Order().ToArray(), failed, went = went || go }), StateScope, cancellationToken).ConfigureAwait(false);
            if (!go)
            {
                return;
            }

            // A first branch that ended well goes on whatever the others do.
            failed = _first ? message.Port == ErrorPolicy.ErrorPort : failed;

            var (variables, references) = Containers.Resolver(context, services, placement);
            if (failed)
            {
                switch (_policy.Action)
                {
                    case ErrorAction.Branch:
                        await context.SendMessageAsync(new NodeActivation(parallel.Id, ErrorPolicy.ErrorPort, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
                        return;
                    case ErrorAction.Default:
                        await variables.SetOutputsAsync(parallel.Id, _policy.DefaultOutputs ?? JsonSerializer.SerializeToElement(new { }), cancellationToken).ConfigureAwait(false);
                        await context.SendMessageAsync(new NodeActivation(parallel.Id, CanvasEdge.DefaultPort, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
                        return;
                    default:
                        const string Failure = "A branch of the Parallel ended on its error port.";
                        await context.AddEventAsync(new NodeFailedEvent(parallel.Id, ParallelNodeFactory.BranchFailedCode, Failure, TimeSpan.Zero), cancellationToken).ConfigureAwait(false);
                        throw new NodeFailedException(ParallelNodeFactory.BranchFailedCode, Failure);
                }
            }

            await variables.SetOutputsAsync(parallel.Id, await Containers.OutputsAsync(parallel, references, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            await context.SendMessageAsync(new NodeActivation(parallel.Id, CanvasEdge.DefaultPort, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
    }
}
