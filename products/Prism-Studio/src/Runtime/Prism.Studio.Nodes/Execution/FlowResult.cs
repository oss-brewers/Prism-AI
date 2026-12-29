using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// The result of a flow run (L05, section 4; L07, section 5): yielded each time a node no edge leaves comes to an end, from that node's outputs,
/// so that the instance's result is the last one: <c>{ node, text, output, sources }</c>, where <c>text</c> is the node's <c>text</c> output when
/// it has one, <c>output</c> its outputs, and <c>sources</c> its <c>sources</c>. A subflow's node reads it as the child's result (T7.3).
/// </summary>
public sealed class FlowResultExecutor : Executor<NodeActivation>, IResettableExecutor
{
    /// <summary>The executor's id.</summary>
    public const string ExecutorId = "flow:result";

    private readonly IRunBlobStore? _blobs;
    private readonly RunActivationContext? _run;

    /// <summary>The end of a flow.</summary>
    /// <param name="blobs">Where a large output is kept.</param>
    /// <param name="run">The run.</param>
    public FlowResultExecutor(IRunBlobStore? blobs, RunActivationContext? run)
        : base(ExecutorId)
    {
        _blobs = blobs;
        _run = run;
    }

    /// <summary>Ready for another run: it keeps nothing of a run.</summary>
    public ValueTask ResetAsync() => ValueTask.CompletedTask;

    /// <summary>The result of a flow from the outputs of the node that ended it.</summary>
    public static JsonElement Of(string nodeId, JsonElement? outputs)
    {
        var output = outputs is { ValueKind: not JsonValueKind.Undefined } value ? value : Prism.Studio.Plans.PlanJson.EmptyObject;
        var text = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        var sources = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("sources", out var s) && s.ValueKind == JsonValueKind.Array ? s : JsonSerializer.SerializeToElement(Array.Empty<object>());
        return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["node"] = nodeId,
            ["text"] = text ?? string.Empty,
            ["output"] = output,
            ["sources"] = sources,
        });
    }

    /// <inheritdoc />
    public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var outputs = await new VariableStore(context, _blobs, _run).GetOutputsAsync(message.FromNodeId, cancellationToken).ConfigureAwait(false);
        await context.YieldOutputAsync(Of(message.FromNodeId, outputs), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).YieldsOutputTypes([typeof(JsonElement)]);
}
