using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.Agents.Tests;

/// <summary>
/// A Begin of agent canvases that takes the agent modes and a form, standing in for the Begin of WP-6.5. It seeds <c>sys</c> and <c>conv</c> from the run's input and writes
/// what it was given as its outputs.
/// </summary>
internal sealed class StubBeginFactory : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "begin",
        DisplayName = "Begin",
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string"},"inputs":{"type":"array"}}}"""),
        Outputs = [new NodePort("default", "message")],
        OutputValues = [new NodeValue("query"), new NodeValue("inputs"), new NodeValue("files"), new NodeValue("history"), new NodeValue("turns"), new NodeValue("conv")],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var input = AgentRunInput.From(await execution.Context.ReadStateAsync<System.Text.Json.JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken));
            await execution.Variables.SetAsync(VariableScopes.System, "query", System.Text.Json.JsonSerializer.SerializeToElement(input.Query ?? string.Empty), cancellationToken);
            if (input.Variables.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var variable in input.Variables.EnumerateObject())
                {
                    await execution.Variables.SetAsync(VariableScopes.Conversation, variable.Name, variable.Value, cancellationToken);
                }
            }

            return NodeResult.WithOutputs(new
            {
                query = input.Query,
                inputs = input.Inputs,
                files = input.Files.Select(file => file.Name).ToList(),
                history = input.History.Select(message => $"{message.Role}:{message.Content}").ToList(),
                turns = input.ConversationTurns,
                conv = input.Variables,
            });
        }
    }
}

/// <summary>An agent node whose configuration names a model, datasets, tools and a credential, as the real one will.</summary>
internal sealed class StubAgentNodeFactory : IWorkflowNodeFactory
{
    public const string TypeId = "test.agent";

    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = TypeId,
        DisplayName = "Test agent",
        Category = NodeCategory.Agent,
        Description = "Answers with a model.",
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "model":{"type":"string","x-prismrag-resource":"model"},
              "datasets":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"dataset"},
              "tools":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"tool"},
              "credential":{"type":"string","x-prismrag-resource":"credential"},
              "skillSpaces":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"skill_space"},
              "prompt":{"type":"string"}
            }}
            """),
        Inputs = [new NodePort("in", "message", IsRequired: false, AllowsMultiple: true)],
        Outputs = [new NodePort("default", "message")],
        ConfiguredOutputs = "routes",
        ConfiguredValues = "extras",
        OutputValues = [new NodeValue("content", NodeValueTypes.String, "The answer.")],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException("The stub is not run.");
}

/// <summary>A container type, for the catalogue's body scope and values; no canvas of the tests uses it.</summary>
internal sealed class StubLoopFactory : IWorkflowNodeFactory
{
    public const string TypeId = "test.loop";

    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = TypeId,
        DisplayName = "Test loop",
        Category = NodeCategory.Agent,
        BodyScope = "loop",
        BodyValues = [new NodeValue("index", NodeValueTypes.Number, "The round.")],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException("The stub is not run.");
}

/// <summary>A node type whose resources sit deep in its schema, for the unit tests of <c>CanvasResources</c>.</summary>
internal sealed class StubNestedFactory : IWorkflowNodeFactory
{
    public const string TypeId = "test.nested";

    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = TypeId,
        DisplayName = "Test nested",
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "fallback":{"type":"object","properties":{"model":{"type":"string","x-prismrag-resource":"model"}}},
              "routes":{"type":"array","items":{"type":"object","properties":{"dataset":{"type":"string","x-prismrag-resource":"dataset"},"label":{"type":"string"}}}},
              "anything":true,
              "plain":{"type":"string"},
              "tools":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"tool"}
            }}
            """),
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException("The stub is not run.");
}

/// <summary>A tool of the catalogue.</summary>
internal sealed class StubToolProvider : IAgentToolProvider
{
    public const string ToolName = "test.search";

    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = ToolName,
            Description = "Searches the test index.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"query":{"type":"string"}}}"""),
            CredentialKinds = ["api-key"],
            HasSideEffects = false,
        },
    ];

    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The stub is not run.");
}
