using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>
/// A pipeline node of the workflow engine that runs an ingestion stage (C1.4): it reads the hand-off from the workflow's
/// state, runs the stage and writes the hand-off back. Custom canvas pipelines run so until C4.4, and every pipeline on
/// the engine <c>workflow</c> until C3.6.
/// </summary>
/// <param name="executorId">The executor's id.</param>
/// <param name="node">The node.</param>
/// <param name="services">The host's services.</param>
/// <param name="stage">The stage.</param>
internal sealed class StageNodeExecutor(string executorId, NodeDefinition node, IServiceProvider services, IIngestionStage stage)
    : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
{
    /// <inheritdoc />
    protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var context = execution.Context;
        var begin = node.TypeId == PipelineNodeTypes.Begin;
        var stageExecution = new StageExecution(node.Id, node.TypeId, node.Config, services)
        {
            Handoff = begin ? null : await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false),
            Input = begin ? await context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false) : default,
            Progress = (progress, token) => context.AddEventAsync(new StageProgressEvent(node.Id, IngestionStages.Of(node.TypeId), progress.Fraction, progress.Message), token),
        };
        var outcome = await stage.RunAsync(stageExecution, cancellationToken).ConfigureAwait(false);
        await outcome.Handoff.WriteAsync(context, cancellationToken).ConfigureAwait(false);
        return NodeResult.Default;
    }
}
