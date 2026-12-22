using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.Agents.Tests;

/// <summary>The scripted node types of the run tests, each made from the node and the compiler's services.</summary>
internal abstract class ScriptedNodeFactory(string typeId, string schema = """{"type":"object"}""", IReadOnlyList<string>? requestPorts = null) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = NodeCategory.Agent,
        ConfigSchema = JsonSchemaDocument.Parse(schema),
        RequestPorts = requestPorts ?? [],
        OutputValues = [new NodeValue("text"), new NodeValue("answer"), new NodeValue("approved")],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    public abstract ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}

/// <summary>Says its <c>text</c> as an agent's content, and writes it as <c>text</c>.</summary>
internal sealed class SayNodeFactory() : ScriptedNodeFactory("test.say")
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var text = execution.Inputs.TryGetProperty("text", out var value) ? value.ToString() : string.Empty;
            await execution.Context.AddEventAsync(new AgentResponseUpdateEvent(Id, new AgentResponseUpdate(ChatRole.Assistant, text)), cancellationToken);
            return NodeResult.WithOutputs(new { text });
        }
    }
}

/// <summary>Sets the conversation variable <c>key</c> to <c>value</c>.</summary>
internal sealed class RememberNodeFactory() : ScriptedNodeFactory("test.remember")
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            await execution.Variables.SetAsync(VariableScopes.Conversation, execution.Inputs.GetProperty("key").GetString()!, execution.Inputs.GetProperty("value"), cancellationToken);
            return NodeResult.Default;
        }
    }
}

/// <summary>Asks a person for input, and writes the reply as <c>answer</c>.</summary>
internal sealed class AskNodeFactory() : ScriptedNodeFactory("test.ask", requestPorts: [NodeRequestKinds.Input])
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            execution.AskAsync(NodeRequestKinds.Input, execution.Inputs, cancellationToken);

        protected override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
            new(NodeResult.WithOutputs(new { answer = reply }));
    }
}

/// <summary>Asks a person to approve, and writes whether they did as <c>approved</c>.</summary>
internal sealed class ApproveNodeFactory() : ScriptedNodeFactory("test.approve", requestPorts: [NodeRequestKinds.Approval])
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            execution.AskAsync(NodeRequestKinds.Approval, execution.Inputs, cancellationToken);

        protected override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
            new(NodeResult.WithOutputs(new { approved = reply.GetProperty("approved").GetBoolean() }));
    }
}

/// <summary>Works for <c>seconds</c>, or until the run is cancelled.</summary>
internal sealed class WaitNodeFactory() : ScriptedNodeFactory("test.wait")
{
    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => new Executor(context.ExecutorId, node, context.Services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(execution.Inputs.GetProperty("seconds").GetDouble()), cancellationToken);
            return NodeResult.Default;
        }
    }
}
