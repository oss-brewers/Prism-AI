using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// The start of a canvas compiled for a run: it takes the run's input, which a workflow host passes as JSON, keeps it in
/// the workflow state, where Begin and the nodes after it read it, and activates Begin. A canvas compiled without it
/// starts from <see cref="CompiledWorkflow.Start"/>.
/// </summary>
public sealed class RunInputExecutor() : Executor<JsonElement>(ExecutorId), IResettableExecutor
{
    /// <summary>Ready for another run: it keeps nothing of a run but in the workflow's state.</summary>
    public ValueTask ResetAsync() => ValueTask.CompletedTask;

    /// <summary>The executor's id.</summary>
    public const string ExecutorId = "run:input";

    /// <summary>The state scope the input is kept in.</summary>
    public const string StateScope = "run";

    /// <summary>The state key the input is kept under.</summary>
    public const string StateKey = "input";

    /// <inheritdoc />
    public override async ValueTask HandleAsync(JsonElement message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.QueueStateUpdateAsync(StateKey, message.Clone(), StateScope, cancellationToken).ConfigureAwait(false);
        await context.SendMessageAsync(CompiledWorkflow.Start, targetId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
}
