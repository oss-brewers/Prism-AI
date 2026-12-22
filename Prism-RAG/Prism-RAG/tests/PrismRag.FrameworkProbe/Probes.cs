using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace PrismRag.FrameworkProbe;

// Each probe references the framework members that the design depends on (design document 04, section 14).
// The lambdas are never run: that they compile is the check. A member that is removed, renamed or changes
// its signature in a framework upgrade breaks the build here, before it breaks the product.
//
// The protected override points of the two provider base classes (ProvideAIContextAsync, StoreAIContextAsync,
// ProvideChatHistoryAsync, StoreChatHistoryAsync) are overridden by the providers in AgentSmokeTests.

/// <summary>Members of Microsoft.Agents.AI.Abstractions.</summary>
internal static class AgentAbstractionsProbe
{
    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (AIAgent agent, AgentSession session, AgentRunOptions options, CancellationToken ct) => agent.RunAsync("message", session, options, ct),
        (AIAgent agent, AgentSession session, AgentRunOptions options, CancellationToken ct) => agent.RunStreamingAsync("message", session, options, ct),
        (AIAgent agent, CancellationToken ct) => agent.CreateSessionAsync(ct),
        (AIAgent agent, AgentSession session, CancellationToken ct) => agent.SerializeSessionAsync(session, null, ct),
        (AIAgent agent, JsonElement state, CancellationToken ct) => agent.DeserializeSessionAsync(state, null, ct),
        (AgentSession session) => session.StateBag,
        (AgentResponse response) => (response.Text, response.Messages, response.Usage),
        (AgentResponseUpdate update) => (update.Text, update.Contents, update.Role),
        (AIContextProvider provider, AIContextProvider.InvokingContext context, CancellationToken ct) => provider.InvokingAsync(context, ct),
        (AIContextProvider provider, AIContextProvider.InvokedContext context, CancellationToken ct) => provider.InvokedAsync(context, ct),
        (AIContextProvider.InvokingContext context) => (context.Agent, context.Session, context.AIContext),
        (AIContextProvider.InvokedContext context) => (context.RequestMessages, context.ResponseMessages, context.InvokeException),
        (AIContext context) => (context.Instructions, context.Messages, context.Tools),
        (ChatHistoryProvider provider, ChatHistoryProvider.InvokingContext context, CancellationToken ct) => provider.InvokingAsync(context, ct),
        (ChatHistoryProvider provider, ChatHistoryProvider.InvokedContext context, CancellationToken ct) => provider.InvokedAsync(context, ct),
    ];

    /// <summary>InnerAgent is protected, so it is probed from a derived type.</summary>
    private abstract class DelegatingProbe(AIAgent inner) : DelegatingAIAgent(inner)
    {
        protected AIAgent Inner => InnerAgent;
    }
}

/// <summary>Members of Microsoft.Agents.AI.</summary>
internal static class AgentsProbe
{
    // Finding 1 in ProbeFindings.md: the framework marks the compaction types as experimental (MAAI001) although they
    // ship in a stable package. The product may use them only behind its own interface, with this one suppression.
#pragma warning disable MAAI001
    internal static IReadOnlyList<Type> Types { get; } =
    [
        typeof(ChatClientAgent), typeof(ChatClientAgentOptions), typeof(AIAgentBuilder),
        typeof(CompactionProvider), typeof(SlidingWindowCompactionStrategy), typeof(SummarizationCompactionStrategy),
        typeof(ToolResultCompactionStrategy), typeof(TruncationCompactionStrategy), typeof(ContextWindowCompactionStrategy),
        typeof(PipelineCompactionStrategy), typeof(TodoProvider), typeof(AgentSkillsProvider), typeof(AgentSkillsSource),
        typeof(ToolApprovalAgent),
    ];
#pragma warning restore MAAI001

    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (IChatClient client, ChatClientAgentOptions options) => client.AsAIAgent(options),
        (IChatClient client) => client.AsAIAgent(instructions: "instructions", name: "name"),
        (ChatClientAgentOptions options) => (options.ChatOptions, options.ChatHistoryProvider, options.AIContextProviders),
        (AIAgent agent) => agent.AsBuilder(),
        (AIAgentBuilder builder) => builder.Use(inner => inner).UseOpenTelemetry().UseLogging().Build(),
        (AIAgent agent, AgentSession session) => agent.AsAIFunction(session: session),
    ];
}

/// <summary>Members of Microsoft.Agents.AI.Workflows that the smoke tests do not already exercise.</summary>
internal static class WorkflowsProbe
{
    internal static IReadOnlyList<Type> Types { get; } =
    [
        typeof(Executor), typeof(Executor<>), typeof(Executor<,>), typeof(MessageHandlerAttribute), typeof(ExecutorBinding),
        typeof(ICheckpointStore<>), typeof(CheckpointInfo), typeof(ExternalRequest), typeof(ExternalResponse),
        typeof(WorkflowStartedEvent), typeof(ExecutorInvokedEvent), typeof(ExecutorCompletedEvent), typeof(ExecutorFailedEvent),
        typeof(SuperStepStartedEvent), typeof(SuperStepCompletedEvent), typeof(AgentResponseUpdateEvent), typeof(RequestInfoEvent),
        typeof(WorkflowOutputEvent), typeof(WorkflowErrorEvent),
    ];

    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (WorkflowBuilder builder, ExecutorBinding source, ExecutorBinding target) => builder.AddEdge(source, target),
        (WorkflowBuilder builder, ExecutorBinding source, ExecutorBinding target) => builder.AddEdge<string>(source, target, message => message is { Length: > 0 }),
        (WorkflowBuilder builder, ExecutorBinding source, ExecutorBinding[] targets) => builder.AddFanOutEdge(source, targets),
        (WorkflowBuilder builder, ExecutorBinding[] sources, ExecutorBinding target) => builder.AddFanInBarrierEdge(sources, target),
        (WorkflowBuilder builder, ExecutorBinding executor) => builder.WithOutputFrom(executor).Build(),
        (IWorkflowContext context, CancellationToken ct) => context.SendMessageAsync("message", ct),
        (IWorkflowContext context, CancellationToken ct) => context.YieldOutputAsync("output", ct),
        (IWorkflowContext context, WorkflowEvent workflowEvent, CancellationToken ct) => context.AddEventAsync(workflowEvent, ct),
        (IWorkflowContext context, CancellationToken ct) => context.ReadStateAsync<int>("key", ct),
        (IWorkflowContext context, CancellationToken ct) => context.QueueStateUpdateAsync("key", 1, ct),
        (IWorkflowContext context) => context.RequestHaltAsync(),
        () => RequestPort.Create<string, int>("port"),
        (Executor executor) => executor.BindExecutor(),
        (Workflow workflow) => workflow.BindAsExecutor("child"),
        (AIAgent agent) => agent.BindAsExecutor(emitEvents: true),
        (RequestPort port) => port.BindAsExecutor(),
        (Workflow workflow, CancellationToken ct) => InProcessExecution.RunStreamingAsync(workflow, "input", cancellationToken: ct),
        (Workflow workflow, CheckpointInfo checkpoint, CheckpointManager manager, CancellationToken ct) => InProcessExecution.ResumeStreamingAsync(workflow, checkpoint, manager, ct),
        () => InProcessExecution.Lockstep,
        (StreamingRun run, CancellationToken ct) => run.WatchStreamAsync(ct),
        (StreamingRun run, ExternalResponse response) => run.SendResponseAsync(response),
        (StreamingRun run) => run.CancelRunAsync(),
        (ICheckpointStore<JsonElement> store) => CheckpointManager.CreateJson(store),
        (CheckpointManager manager, CancellationToken ct) => manager.GetLatestCheckpointAsync("session", ct),
        (AIAgent[] agents) => AgentWorkflowBuilder.BuildSequential(agents),
        (AIAgent[] agents) => AgentWorkflowBuilder.BuildConcurrent(agents),
    ];
}

/// <summary>Members of Microsoft.Agents.AI.Harness.</summary>
internal static class HarnessProbe
{
    internal static IReadOnlyList<Type> Types { get; } = [typeof(HarnessAgent), typeof(HarnessAgentOptions)];

    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (IChatClient client, HarnessAgentOptions options) => client.AsHarnessAgent(options),
    ];
}

/// <summary>Members of Microsoft.Extensions.AI.</summary>
internal static class ExtensionsAIProbe
{
    internal static IReadOnlyList<Type> Types { get; } =
    [
        typeof(IChatClient), typeof(ChatClientBuilder), typeof(IEmbeddingGenerator<,>), typeof(AIFunction), typeof(AIFunctionFactory),
        typeof(ChatOptions), typeof(ChatResponseFormat), typeof(TextReasoningContent), typeof(FunctionCallContent),
        typeof(FunctionResultContent), typeof(UsageDetails),
    ];

    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (IChatClient client) => new ChatClientBuilder(client).UseOpenTelemetry().UseFunctionInvocation().Use(inner => inner).Build(),
        (IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions options, CancellationToken ct) => client.GetResponseAsync(messages, options, ct),
        (IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions options, CancellationToken ct) => client.GetStreamingResponseAsync(messages, options, ct),
        (IEmbeddingGenerator<string, Embedding<float>> generator, string[] values, CancellationToken ct) => generator.GenerateAsync(values, cancellationToken: ct),
        () => AIFunctionFactory.Create((string text) => text, "name", "description"),
        (JsonElement schema) => ChatResponseFormat.ForJsonSchema(schema, "name", "description"),
        (ChatOptions options) => (options.Tools, options.ResponseFormat, options.Temperature, options.MaxOutputTokens),
        (UsageDetails usage) => (usage.InputTokenCount, usage.OutputTokenCount, usage.TotalTokenCount),
        (FunctionCallContent call) => (call.CallId, call.Name, call.Arguments),
        (FunctionResultContent result) => (result.CallId, result.Result),
        (TextReasoningContent reasoning) => reasoning.Text,
    ];
}

/// <summary>Members of ModelContextProtocol. The server side is exercised by McpSmokeTests.</summary>
internal static class McpProbe
{
    internal static IReadOnlyList<Type> Types { get; } = [typeof(McpClient), typeof(McpClientTool), typeof(HttpClientTransport), typeof(HttpClientTransportOptions)];

    internal static IReadOnlyList<Delegate> Members { get; } =
    [
        (HttpClientTransportOptions options) => new HttpClientTransport(options),
        (IClientTransport transport, CancellationToken ct) => McpClient.CreateAsync(transport, cancellationToken: ct),
        (McpClient client, CancellationToken ct) => client.ListToolsAsync(cancellationToken: ct),
        (McpClientTool tool) => (AIFunction)tool,
    ];
}
