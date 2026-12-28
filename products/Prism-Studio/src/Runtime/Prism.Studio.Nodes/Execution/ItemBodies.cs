using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// The bodies of Iterations run as child runs, one per item (design document 04, section 5.3). Such a run's version is
/// its canvas's definition hash and the container's id, <c>&lt;hash&gt;:&lt;containerId&gt;</c>: the run service finds
/// the canvas by the hash and compiles the container's body alone (<see cref="FlowWiring.WireItemBody"/>).
/// </summary>
public static class ItemBodies
{
    /// <summary>The version of a container's body in a canvas version.</summary>
    public static string VersionOf(string definitionHash, string containerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerId);
        return $"{Parse(definitionHash).DefinitionHash}:{containerId}";
    }

    /// <summary>The canvas's definition hash of a version, and the container whose body it is, or null for a whole canvas.</summary>
    public static (string DefinitionHash, string? Container) Parse(string versionHash)
    {
        ArgumentNullException.ThrowIfNull(versionHash);
        var colon = versionHash.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return (versionHash, null);
        }

        var last = versionHash.LastIndexOf(':', StringComparison.Ordinal);
        return (versionHash[..colon], versionHash[(last + 1)..]);
    }

    /// <summary>The workflow of the body of a container of the run's canvas, which the container's items run as child runs.</summary>
    /// <exception cref="InvalidOperationException">The run was not compiled by the run service, so its canvas is not known.</exception>
    public static Prism.Studio.Artefacts.ArtefactRef Of(RunActivationContext run, string containerId)
    {
        ArgumentNullException.ThrowIfNull(run);
        var workflow = run.Workflow ?? throw new InvalidOperationException("The run's canvas is not known: its items cannot run as child runs.");
        return workflow with { Version = VersionOf(workflow.Version, containerId) };
    }
}

/// <summary>What a child run of an item is given: the item, its index, and the variables of the parent it may read.</summary>
/// <param name="Item">The item.</param>
/// <param name="Index">Its place among the items, from 0.</param>
public sealed record ItemBodyInput(JsonElement Item, int Index)
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The parent's variables by scope and key: its system and conversation variables and the outputs of its nodes.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> Variables { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>();

    /// <summary>The run, workflow instance and Iteration that started the child, which the runtime wakes when it ends; null for a child an iteration
    /// waits for within its step. It is read as a run's <see cref="AgentRunInput.Parent"/>.</summary>
    public FlowParent? Parent { get; init; }

    /// <summary>The input as the child run's JSON.</summary>
    public JsonElement ToJson() => JsonSerializer.SerializeToElement(this, _options);

    /// <summary>The input of a child run.</summary>
    public static ItemBodyInput From(JsonElement json) =>
        json.Deserialize<ItemBodyInput>(_options) ?? throw new JsonException("An item's input is a JSON object.");
}

/// <summary>
/// The start of an item's child run: it seeds the parent's variables and the item scope, which the body reads as
/// <c>{{item}}</c>, keeps the item's index beside it, and activates the body's entry.
/// </summary>
/// <param name="containerId">The container whose body this is.</param>
/// <param name="blobs">Where large values are kept.</param>
/// <param name="run">The child run.</param>
public sealed class ItemInputExecutor(string containerId, IRunBlobStore? blobs = null, RunActivationContext? run = null) : Executor<JsonElement>(ExecutorId), IResettableExecutor
{
    /// <summary>Ready for another run: it keeps nothing of a run but in the workflow's state.</summary>
    public ValueTask ResetAsync() => ValueTask.CompletedTask;

    /// <summary>The executor's id.</summary>
    public const string ExecutorId = "item:input";

    /// <inheritdoc />
    public override async ValueTask HandleAsync(JsonElement message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var input = ItemBodyInput.From(message);
        var variables = new VariableStore(context, blobs, run);
        await context.QueueStateUpdateAsync(RunInputExecutor.StateKey, message.Clone(), RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false);
        foreach (var (scope, values) in input.Variables)
        {
            foreach (var (key, value) in values.Where(pair => pair.Value.ValueKind != JsonValueKind.Undefined))
            {
                await variables.SetAsync(scope, key, value, cancellationToken).ConfigureAwait(false);
            }
        }

        var item = VariableScopes.ItemOf(containerId);
        await variables.SetAsync(item, VariableScopes.ItemKey, input.Item.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement<object?>(null) : input.Item, cancellationToken).ConfigureAwait(false);
        await variables.SetAsync(item, "index", JsonSerializer.SerializeToElement(input.Index), cancellationToken).ConfigureAwait(false);
        await context.SendMessageAsync(CompiledWorkflow.Start, targetId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
}

/// <summary>
/// The end of an item's child run: once a last node of the body is done, it resolves the container's <c>outputs</c>, each
/// a name and a value that may reference the body's nodes and the item, and yields them as one object, the child's output.
/// </summary>
public sealed class ItemOutputExecutor : Executor<NodeActivation>, IResettableExecutor
{
    /// <summary>Ready for another run: it keeps nothing of a run but in the workflow's state.</summary>
    public ValueTask ResetAsync() => ValueTask.CompletedTask;

    private const string StateScope = "item";
    private const string StateKey = "yielded";

    private readonly CanvasNode _container;
    private readonly IRunBlobStore? _blobs;
    private readonly RunActivationContext? _run;
    private readonly CanvasNodePlacement? _placement;
    private readonly TemplateRenderer _renderer;

    /// <summary>The end of a container's body.</summary>
    /// <param name="container">The container.</param>
    /// <param name="services">What the compiler hands the body's nodes, with the body's placement.</param>
    public ItemOutputExecutor(CanvasNode container, IServiceProvider services)
        : base($"{FlowWiring.ExecutorId(container)}:output")
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(services);
        _container = container;
        _blobs = services.GetService<IRunBlobStore>();
        _run = services.GetService<RunActivationContext>();
        _placement = services.GetService<CanvasNodePlacement>();
        _renderer = services.GetService<TemplateRenderer>() ?? new TemplateRenderer();
    }

    /// <summary>The named values of a container's <c>outputs</c> configuration, in order.</summary>
    public static IReadOnlyList<(string Name, JsonElement Value)> Outputs(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array
            ? [.. outputs.EnumerateArray()
                .Where(output => output.ValueKind == JsonValueKind.Object && output.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString()!.Length > 0)
                .Select(output => (output.GetProperty("name").GetString()!, output.TryGetProperty("value", out var value) ? value : JsonSerializer.SerializeToElement<object?>(null)))]
            : [];

    /// <inheritdoc />
    public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if ((await context.ReadStateAsync<JsonElement>(StateKey, StateScope, cancellationToken).ConfigureAwait(false)).ValueKind == JsonValueKind.True)
        {
            return;
        }

        await context.QueueStateUpdateAsync(StateKey, JsonSerializer.SerializeToElement(true), StateScope, cancellationToken).ConfigureAwait(false);
        var references = new ReferenceResolver(new VariableStore(context, _blobs, _run), _run?.Environment ?? EnvironmentVariables.Empty, _placement, _renderer);
        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in Outputs(_container.Config))
        {
            outputs[name] = await references.ResolveValueAsync(value, cancellationToken).ConfigureAwait(false);
        }

        await context.YieldOutputAsync(JsonSerializer.SerializeToElement(outputs), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).YieldsOutputTypes([typeof(JsonElement)]);
}
