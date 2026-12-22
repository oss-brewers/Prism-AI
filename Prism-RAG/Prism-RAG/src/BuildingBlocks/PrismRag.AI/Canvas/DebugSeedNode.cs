using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;

namespace PrismRag.AI.Canvas;

/// <summary>
/// The first node of a node run alone (FR-AGT-042): it writes the values the run's input gives under <c>debug</c> (the
/// outputs of the nodes the node reads, and <c>sys</c> and <c>conv</c> values) before the node runs. It is the run
/// service's own and the catalogue does not show it.
/// </summary>
public sealed class DebugSeedNodeFactory : IWorkflowNodeFactory
{
    /// <summary>The type id.</summary>
    public const string TypeId = "debug.seed";

    /// <summary>The hint that keeps a node type out of the catalogue a canvas draws from.</summary>
    public const string HiddenHint = "hidden";

    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = TypeId,
        DisplayName = "Debug inputs",
        Category = NodeCategory.Shared,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{}}"""),
        UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { [HiddenHint] = "true" },
    };

    /// <inheritdoc />
    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Executor(context.ExecutorId, node, context.Services);
    }

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var input = AgentRunInput.From(await execution.Context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false));
            if (input.Debug is not { ValueKind: JsonValueKind.Object } values)
            {
                return NodeResult.Default;
            }

            foreach (var (property, scope) in new[] { ("nodes", VariableScopes.Nodes), ("sys", VariableScopes.System), ("conv", VariableScopes.Conversation) })
            {
                if (values.TryGetProperty(property, out var given) && given.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in given.EnumerateObject())
                    {
                        await execution.Variables.SetAsync(scope, entry.Name, entry.Value, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            return NodeResult.Default;
        }
    }
}
