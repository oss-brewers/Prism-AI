using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;

namespace PrismRag.Agents.Tests;

/// <summary>
/// A Begin that takes the agent modes, standing in for the agent Begin of WP-6.5: the shared Begin the Ingestion module
/// registers has no configuration.
/// </summary>
internal sealed class StubBeginFactory : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "begin",
        DisplayName = "Begin",
        Category = NodeCategory.Shared,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string"}}}"""),
        Outputs = [new NodePort("default", "message")],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotSupportedException("The stub is not run.");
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
              "prompt":{"type":"string"}
            }}
            """),
        Outputs = [new NodePort("default", "message")],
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
