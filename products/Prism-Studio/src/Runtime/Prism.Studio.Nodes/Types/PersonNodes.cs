using System.Text.Json;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;

namespace Prism.Studio.Nodes.Types;

/// <summary>
/// Await response (T7.4; L05, section 6): asks a person through the node's request port <c>input:&lt;node&gt;</c>, its question kept in the
/// state under <c>ask/&lt;node&gt;</c>, and parks the instance until the answer comes, holding no process. The question is the node's
/// <c>prompt</c> and, where it has one, its form (<c>schema</c>). An answer that does not fit the form is refused by the run plane before the
/// instance moves; one that reaches the node all the same asks again, with the faults, so the wait continues. The answer is written as
/// <c>answer</c>.
/// </summary>
public sealed class AwaitResponseNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "await-response";

    /// <summary>The faults of an answer against a question's form: empty when it fits, or when the question has no form.</summary>
    public static IReadOnlyList<string> Faults(JsonElement question, JsonElement answer)
    {
        var data = question.ValueKind == JsonValueKind.Object && question.TryGetProperty("data", out var d) ? d : question;
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? [.. PlanSchema.Validate(schema, answer).Select(e => $"{e.Path}: {e.Message}")]
            : [];
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            execution.AskAsync(NodeRequestKinds.Input, Question(execution.Inputs, []), cancellationToken);

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            var question = Question(execution.Inputs, []);
            var faults = Faults(question, reply);
            return faults.Count > 0
                ? execution.AskAsync(NodeRequestKinds.Input, Question(execution.Inputs, faults), cancellationToken)
                : ValueTask.FromResult(NodeResult.WithOutputs(new Dictionary<string, JsonElement> { ["answer"] = reply }));
        }

        private static JsonElement Question(JsonElement inputs, IReadOnlyList<string> faults)
        {
            var question = new Dictionary<string, object?> { ["prompt"] = Text(inputs, "prompt") ?? string.Empty };
            if (inputs.ValueKind == JsonValueKind.Object && inputs.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object)
            {
                question["schema"] = schema;
            }

            if (faults.Count > 0)
            {
                question["faults"] = faults;
            }

            return JsonSerializer.SerializeToElement(question);
        }
    }
}
