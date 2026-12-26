using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.AI.Runs;
using PrismRag.AI.Skills;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Text;
using PrismRag.Memory.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using ValidationIssue = PrismRag.Abstractions.Common.ValidationIssue;

namespace PrismRag.Plugins.Nodes;

/// <summary>What the nodes that call a model share: the model gateway in a scope of their own, and their failures as node failures.</summary>
internal static class ModelCalls
{
    /// <summary>The code of a node that names something the run cannot reach: a tool, a sub-agent.</summary>
    public const string UnavailableCode = "agent.unavailable";

    /// <summary>An empty JSON object.</summary>
    public static JsonElement EmptyObject { get; } = JsonSerializer.SerializeToElement(new { });

    /// <summary>The workspace the node runs in.</summary>
    public static WorkspaceId Workspace(NodeExecution execution) =>
        execution.Run?.Workspace ?? WorkspaceScope.CurrentWorkspace ?? throw new NodeFailedException(RunLimits.NodeFailedCode, "A model node runs in a workspace.");

    /// <summary>A scope of the platform's services for one activation; the gateway and the retrieval service are scoped.</summary>
    public static AsyncServiceScope Scope(IServiceProvider services) =>
        (services.GetService<IServiceScopeFactory>() ?? throw new NodeFailedException(UnavailableCode, "The platform's services are not available to this run.")).CreateAsyncScope();

    /// <summary>The model gateway of a scope.</summary>
    public static IPlatformModelResolver Resolver(IServiceProvider provider) =>
        provider.GetService<IPlatformModelResolver>() ?? throw new NodeFailedException(UnavailableCode, "The model gateway is not available to this run.");

    /// <summary>A model reference of the configuration, or null for the workspace's default.</summary>
    public static ModelRef? Model(JsonElement config, string property)
    {
        var text = FlowNodeFactory.Text(config, property);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ModelRef.TryParse(text, out var model) ? model : throw new NodeFailedException(RunLimits.InputFailedCode, $"'{text}' is not a model reference: write it as model@instance@provider.");
    }

    /// <summary>The model's description, or null when the gateway cannot give one.</summary>
    public static async Task<ModelDescriptor?> DescribeAsync(IPlatformModelResolver resolver, ModelRef? model, CancellationToken cancellationToken)
    {
        try
        {
            var named = model ?? await resolver.ResolveDefaultAsync(ModelCapabilities.Chat, cancellationToken).ConfigureAwait(false);
            return await resolver.DescribeAsync(named, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException)
        {
            return null;
        }
    }

    /// <summary>A failure of the model gateway or the knowledge base as the node's failure, with its stable code; null for any other.</summary>
    public static NodeFailedException? AsNodeFailure(Exception failure) => failure switch
    {
        ModelResolutionException resolution => new NodeFailedException(resolution.Error.Code, resolution.Message),
        KnowledgeRetrievalException retrieval => new NodeFailedException(retrieval.Error.Code, retrieval.Error.Message),
        ContextWindowExceededException exceeded => new NodeFailedException(ContextWindowExceededException.Code, exceeded.Message),
        _ => null,
    };

    /// <summary>Whether a failure may pass on its own, so that the call is worth trying again.</summary>
    public static bool IsTransient(Exception failure) => failure is TransientPortException or HttpRequestException;

    /// <summary>The integer of a property, or the default when it is absent or not one.</summary>
    public static int Integer(JsonElement config, string property, int fallback) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    /// <summary>The boolean of a property, or the default when it is absent or not one.</summary>
    public static bool Flag(JsonElement config, string property, bool fallback) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    /// <summary>The texts of an array property; none when it is absent.</summary>
    public static IReadOnlyList<string> Texts(JsonElement config, string property) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Where(item => item.Length > 0)]
            : [];

    /// <summary>The datasets of an array property, each written as its id.</summary>
    public static IReadOnlyList<DatasetId> Datasets(JsonElement config, string property)
    {
        var ids = new List<DatasetId>();
        foreach (var text in Texts(config, property))
        {
            ids.Add(DatasetId.TryParse(text, out var id) ? id : throw new NodeFailedException(RunLimits.InputFailedCode, $"'{text}' is not a dataset id."));
        }

        return ids;
    }

    /// <summary>The retrieval settings of a property, the defaults for any left out.</summary>
    public static RetrievalSettings Retrieval(JsonElement config, string property)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return RetrievalSettings.Default;
        }

        try
        {
            return value.Deserialize<RetrievalSettings>(JsonSerializerOptions.Web) ?? RetrievalSettings.Default;
        }
        catch (JsonException failure)
        {
            throw new NodeFailedException(RunLimits.InputFailedCode, $"The retrieval settings are not valid: {failure.Message}");
        }
    }

    /// <summary>The problem of retrieval settings in a configuration, or null.</summary>
    public static string? RetrievalProblem(JsonElement config, string property)
    {
        try
        {
            return Retrieval(config, property).Problem();
        }
        catch (NodeFailedException failure)
        {
            return failure.Message;
        }
    }

    /// <summary>The text of a property, or the run's query when it gives none.</summary>
    public static async ValueTask<string> QueryAsync(NodeExecution execution, string property, CancellationToken cancellationToken)
    {
        if (FlowNodeFactory.Text(execution.Inputs, property) is { Length: > 0 } given)
        {
            return given;
        }

        var query = await execution.Variables.GetAsync(VariableScopes.System, "query", cancellationToken).ConfigureAwait(false);
        return query is { ValueKind: JsonValueKind.String } text ? text.GetString()! : string.Empty;
    }

    /// <summary>Usage as the outputs carry it.</summary>
    public static object Usage(NodeUsage usage) => new { inputTokens = usage.InputTokens, outputTokens = usage.OutputTokens, totalTokens = usage.TotalTokens };

    /// <summary>The usage of a model's response.</summary>
    public static NodeUsage Usage(UsageDetails? details) => new(details?.InputTokenCount ?? 0, details?.OutputTokenCount ?? 0);

    /// <summary>Two usages added.</summary>
    public static NodeUsage Add(NodeUsage first, NodeUsage second) => new(first.InputTokens + second.InputTokens, first.OutputTokens + second.OutputTokens);
}

/// <summary>
/// Agent (FR-AGT-011, FR-AGT-012, FR-AGT-056): a model with its prompts, tools, sub-agents and knowledge, built through
/// <see cref="AgentFactory"/> and run streaming. Its updates are the run's content, reasoning and tool events; it writes
/// <c>content</c>, <c>structured</c> (when it has an output schema), <c>usage</c> and <c>references</c> (its citations).
/// </summary>
public sealed class AgentNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Agent",
    Category = NodeCategory.Agent,
    Description = "Answers with a model, its tools, other agents and the datasets it is given.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "model":{"type":"string","title":"Model","x-prismrag-resource":"model"},
          "generation":{"type":"object","properties":{
            "temperature":{"type":"number","minimum":0,"maximum":2},"topP":{"type":"number","minimum":0,"maximum":1},
            "presencePenalty":{"type":"number","minimum":-2,"maximum":2},"frequencyPenalty":{"type":"number","minimum":-2,"maximum":2},
            "maxOutputTokens":{"type":"integer","minimum":1}}},
          "systemPrompt":{"type":"string","title":"System prompt"},
          "userPrompt":{"type":"string","title":"User prompt"},
          "tools":{"type":"array","title":"Tools","items":{"type":"string"},"x-prismrag-resource":"tool"},
          "toolSettings":{"type":"object","title":"Settings of the tools, by name"},
          "mcpTools":{"type":"array","title":"MCP tools","items":{"type":"object"}},
          "subAgents":{"type":"array","title":"Agents it may call","items":{"type":"string"}},
          "datasets":{"type":"array","title":"Datasets","items":{"type":"string"},"x-prismrag-resource":"dataset"},
          "retrieval":{"type":"object","title":"Retrieval settings"},
          "memory":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"},
          "memoryTopN":{"type":"integer","minimum":1,"maximum":50,"title":"Memories recalled"},
          "memorySave":{"type":"boolean","title":"Save the exchange to the memories"},
          "skillSpaces":{"type":"array","title":"Skill spaces","items":{"type":"string"},"x-prismrag-resource":"skill_space"},
          "history":{"type":"boolean","title":"Include the conversation"},
          "compaction":{"type":"string","enum":["automatic","window","off"]},
          "windowSize":{"type":"integer","minimum":1,"title":"Message window"},
          "maxReflectionRounds":{"type":"integer","minimum":1,"maximum":50},
          "retries":{"type":"integer","minimum":0,"maximum":10},
          "retryDelayMs":{"type":"integer","minimum":0,"maximum":60000},
          "toolTimeoutMs":{"type":"integer","minimum":0,"maximum":600000},
          "citations":{"type":"boolean"},
          "outputSchema":{"type":"object","title":"Structured output"}
        }}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("content", NodeValueTypes.String, "The answer."),
        new NodeValue("structured", NodeValueTypes.Any, "The answer as JSON, when the node has an output schema."),
        new NodeValue("usage", NodeValueTypes.Object, "The model tokens, its sub-agents' included."),
        new NodeValue("references", NodeValueTypes.Object, "The answer's citations and the sources they point to."),
    ],
    RequestPorts = [NodeRequestKinds.Approval],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "agent" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The type's id.</summary>
    public const string TypeIdValue = "agent";

    /// <summary>The user prompt when the node gives none: the run's query.</summary>
    public const string DefaultUserPrompt = "{{sys.query}}";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        if (Text(node.Config, "compaction") == "window" && ModelCalls.Integer(node.Config, "windowSize", 0) < 1)
        {
            issues.Add(new ValidationIssue("windowSize", "A message window keeps at least one turn."));
        }

        if (ModelCalls.RetrievalProblem(node.Config, "retrieval") is { } problem)
        {
            issues.Add(new ValidationIssue("retrieval", problem));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>The skill spaces of a configuration (FR-TOOL-030): the ids it names that are ids, each once.</summary>
    public static IReadOnlyList<Guid> SkillSpaces(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("skillSpaces", out var spaces) && spaces.ValueKind == JsonValueKind.Array
            ? [.. spaces.EnumerateArray().Select(space => space.ValueKind == JsonValueKind.String && Guid.TryParse(space.GetString(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()]
            : [];

    /// <summary>The generation settings of a configuration.</summary>
    public static AgentGeneration Generation(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("generation", out var generation) || generation.ValueKind != JsonValueKind.Object)
        {
            return new AgentGeneration();
        }

        static float? Number(JsonElement value, string name) => value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Number ? found.GetSingle() : null;
        return new AgentGeneration(
            Number(generation, "temperature"),
            Number(generation, "topP"),
            Number(generation, "presencePenalty"),
            Number(generation, "frequencyPenalty"),
            generation.TryGetProperty("maxOutputTokens", out var most) && most.ValueKind == JsonValueKind.Number && most.TryGetInt32(out var tokens) ? tokens : null);
    }

    private sealed class Executor : NodeExecutor
    {
        private readonly IServiceProvider _services;
        private readonly TimeProvider _time;

        public Executor(string executorId, NodeDefinition node, IServiceProvider services)
            : base(executorId, node, services)
        {
            _services = services;
            _time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        }

        private const string StateScope = "agent";

        private static readonly JsonSerializerOptions _json = AIJsonUtilities.DefaultOptions;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            try
            {
                return await RunAsync(execution, reply: null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (ModelCalls.AsNodeFailure(failure) is { } nodeFailure)
            {
                throw nodeFailure;
            }
        }

        // A reply to the approval of tool calls: the conversation goes on from where it waited, the calls approved or rejected.
        protected override async ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            try
            {
                return await RunAsync(execution, reply, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (ModelCalls.AsNodeFailure(failure) is { } nodeFailure)
            {
                throw nodeFailure;
            }
        }

        private async Task<NodeResult> RunAsync(NodeExecution execution, JsonElement? reply, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            await using var scope = ModelCalls.Scope(_services);
            var provider = scope.ServiceProvider;
            var resolver = ModelCalls.Resolver(provider);
            var model = ModelCalls.Model(config, "model");
            var client = await resolver.GetChatClientAsync(model, new ModelUse("agent", NodeId) { Requires = ModelCapabilities.Chat }, cancellationToken).ConfigureAwait(false);
            var descriptor = await ModelCalls.DescribeAsync(resolver, model, cancellationToken).ConfigureAwait(false);
            var counter = descriptor is not null && provider.GetService<ITokenCounterProvider>() is { } counters ? counters.For(descriptor) : FallbackTokenCounter.Instance;
            var generation = Generation(config);
            var window = descriptor?.ContextWindow ?? CompactionSelector.DefaultContextWindow;
            var answerTokens = generation.MaxOutputTokens ?? descriptor?.MaxOutputTokens ?? 0;
            var answerBudget = Math.Min(answerTokens, window - 1);
            var compacting = CompactionSettings.From(Text(config, "compaction"), ModelCalls.Integer(config, "windowSize", 0) is > 0 and var size ? size : null);

            // Without compaction, a request over the window is refused with its own code; with it, the provider keeps the request within it.
            using var guard = compacting.Mode == CompactionMode.Off ? new ContextWindowGuard(client, CompactionSelector.InputBudget(window, answerBudget), counter.Count) : null;
            var guarded = (IChatClient?)guard ?? client;

            var known = await CitationRegistry.ReadAsync(execution.Context, cancellationToken).ConfigureAwait(false);
            var collected = RunSourceCollector.After(known);
            var binder = await SubAgentsAsync(execution, provider, config, cancellationToken).ConfigureAwait(false);
            var tools = new List<AITool>(await ToolsAsync(execution, provider, config, collected, cancellationToken).ConfigureAwait(false));
            if (binder is not null)
            {
                tools.AddRange(binder.Tools);
            }

            var knowledge = ModelCalls.Datasets(config, "datasets") is { Count: > 0 } datasets
                ? new KnowledgeContextProvider(provider.GetRequiredService<IRetrievalService>(), new KnowledgeSettings(datasets, ModelCalls.Retrieval(config, "retrieval")), counter)
                : null;
            var remembering = await MemoryCalls.SettingsAsync(execution, config, cancellationToken).ConfigureAwait(false) is { } memorySettings
                ? new MemoryContextProvider(MemoryCalls.Service(provider), memorySettings)
                : null;
            var compaction = CompactionSelector.ProviderFor(compacting, window, answerBudget, client, provider.GetService<ILoggerFactory>());

            // The skill spaces (FR-TOOL-030): the model sees each skill's name and description, and loads one when the task needs it.
            using var skills = SkillSpaces(config) is { Count: > 0 } spaces && provider.GetService<ISkillSpaceReader>() is { } reader
                ? FileManagerSkillsSource.ProviderFor(spaces, reader, provider.GetService<ISandboxAccess>(), provider.GetService<ILoggerFactory>())
                : null;
            var structured = config.TryGetProperty("outputSchema", out var schema) && schema.ValueKind == JsonValueKind.Object ? new StructuredOutputHandler(schema) : null;
            var spec = new AgentSpec(NodeId)
            {
                Instructions = Text(config, "systemPrompt") is { Length: > 0 } instructions ? instructions : null,
                Generation = generation,
                Tools = ToolTimeouts.Apply(tools, TimeSpan.FromMilliseconds(ModelCalls.Integer(config, "toolTimeoutMs", 0)), _time),
                ContextProviders = [.. new AIContextProvider?[] { knowledge, remembering, skills, compaction }.OfType<AIContextProvider>()],
                MaximumIterations = ModelCalls.Integer(config, "maxReflectionRounds", AgentSpec.DefaultMaximumIterations),
                ResponseFormat = structured?.Format,
            };
            var agent = (provider.GetService<AgentFactory>() ?? new AgentFactory(provider.GetService<ILoggerFactory>())).Create(guarded, spec);

            List<ChatMessage> messages;
            var content = string.Empty;
            var usage = new NodeUsage(0, 0);
            if (reply is { } answer)
            {
                // The conversation as it was when the node asked, with the approval of the calls it waited on.
                var stored = await execution.Context.ReadStateAsync<JsonElement>(NodeId, StateScope, cancellationToken).ConfigureAwait(false);
                messages = stored.GetProperty("messages").Deserialize<List<ChatMessage>>(_json)!;
                content = stored.GetProperty("content").GetString()!;
                usage = new NodeUsage(stored.GetProperty("inputTokens").GetInt64(), stored.GetProperty("outputTokens").GetInt64());
                var approved = answer.TryGetProperty("approved", out var flag) && flag.ValueKind == JsonValueKind.True;
                var reason = answer.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String ? why.GetString() : null;
                var waiting = messages.SelectMany(message => message.Contents).OfType<ToolApprovalRequestContent>()
                    .Where(request => !messages.SelectMany(message => message.Contents).OfType<ToolApprovalResponseContent>().Any(response => response.RequestId == request.RequestId))
                    .ToList();
                messages.Add(new ChatMessage(ChatRole.User, [.. waiting.Select(request => (AIContent)request.CreateResponse(approved, reason))]));
            }
            else
            {
                messages = [];
                if (ModelCalls.Flag(config, "history", fallback: true))
                {
                    messages.AddRange(await HistoryAsync(execution, cancellationToken).ConfigureAwait(false));
                }

                messages.Add(new ChatMessage(ChatRole.User, Text(config, "userPrompt") is { Length: > 0 } prompt ? prompt : await ModelCalls.QueryAsync(execution, "userPrompt", cancellationToken).ConfigureAwait(false)));
            }

            var turn = await AnswerAsync(agent, messages, execution, config, cancellationToken).ConfigureAwait(false);
            content += turn.Content;
            usage = ModelCalls.Add(usage, turn.Usage);
            await CitationRegistry.AddAsync(execution.Context, collected.Sources, cancellationToken).ConfigureAwait(false);
            if (turn.Approvals.Count > 0)
            {
                // A tool call needs a person's approval: the run waits with the conversation kept in its state.
                messages.AddRange(turn.Messages);
                await execution.Context.QueueStateUpdateAsync(NodeId, JsonSerializer.SerializeToElement(new
                {
                    messages = JsonSerializer.SerializeToElement(messages, _json),
                    content,
                    inputTokens = usage.InputTokens,
                    outputTokens = usage.OutputTokens,
                }), StateScope, cancellationToken).ConfigureAwait(false);
                return await execution.AskAsync(NodeRequestKinds.Approval, JsonSerializer.SerializeToElement(new
                {
                    tools = turn.Approvals.Select(request => request.ToolCall is FunctionCallContent call ? (object)new { name = call.Name, arguments = call.Arguments } : new { name = request.ToolCall.CallId, arguments = (object?)null }),
                }), cancellationToken).ConfigureAwait(false);
            }

            JsonElement? value = null;
            if (structured is not null)
            {
                var (parsed, problems) = structured.Parse(content);
                for (var repair = 0; parsed is null && repair < StructuredOutputHandler.Repairs; repair++)
                {
                    messages.Add(new ChatMessage(ChatRole.Assistant, content));
                    messages.Add(new ChatMessage(ChatRole.User, StructuredOutputHandler.RepairPrompt(problems)));
                    var again = await AnswerAsync(agent, messages, execution, config, cancellationToken).ConfigureAwait(false);
                    content = again.Content;
                    usage = ModelCalls.Add(usage, again.Usage);
                    (parsed, problems) = structured.Parse(content);
                }

                value = parsed ?? throw new NodeFailedException(StructuredOutputHandler.InvalidCode, $"The model's answer does not match the output schema after a repair: {problems[0]}");
            }

            var sources = knowledge?.Supplied is { Count: > 0 } own ? own : [.. known, .. collected.Sources];
            var citations = ModelCalls.Flag(config, "citations", fallback: false) && sources.Count > 0
                ? await new AgentCitationHandler(provider.GetRequiredService<ICitationService>()).AttachAsync(content, sources, enabled: true, knowledge?.Prepared?.EmbeddingModel, cancellationToken).ConfigureAwait(false)
                : new CitedAnswer(content, [], []);
            var total = binder is null ? usage : ModelCalls.Add(usage, binder.Binder.Usage);
            return NodeResult.WithOutputs(new
            {
                content,
                structured = value,
                usage = ModelCalls.Usage(total),
                references = References(citations),
            }) with
            { Usage = total };
        }

        // One answer of the model: its text, its tokens, the messages it added and the tool calls it waits to have approved.
        private sealed record Turn(string Content, NodeUsage Usage, IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ToolApprovalRequestContent> Approvals);

        // The model's answer, streamed as the run's events, tried again after a failure that may pass while nothing was streamed.
        private async Task<Turn> AnswerAsync(AIAgent agent, IReadOnlyList<ChatMessage> messages, NodeExecution execution, JsonElement config, CancellationToken cancellationToken)
        {
            var retries = Math.Clamp(ModelCalls.Integer(config, "retries", 0), 0, ErrorPolicy.MaximumRetries);
            var delay = TimeSpan.FromMilliseconds(Math.Max(0, ModelCalls.Integer(config, "retryDelayMs", 0)));
            for (var attempt = 0; ; attempt++)
            {
                var streamed = false;
                try
                {
                    var text = new StringBuilder();
                    var usage = new NodeUsage(0, 0);
                    var updates = new List<AgentResponseUpdate>();
                    var session = await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
                    await foreach (var update in agent.RunStreamingAsync(messages, session, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        streamed = true;
                        updates.Add(update);
                        text.Append(update.Text);
                        foreach (var used in update.Contents.OfType<UsageContent>())
                        {
                            usage = ModelCalls.Add(usage, ModelCalls.Usage(used.Details));
                        }

                        await execution.Context.AddEventAsync(new AgentResponseUpdateEvent(Id, update), cancellationToken).ConfigureAwait(false);
                    }

                    var approvals = updates.SelectMany(update => update.Contents).OfType<ToolApprovalRequestContent>().ToList();
                    return new Turn(text.ToString(), usage, approvals.Count > 0 ? updates.ToAgentResponse().Messages.ToList() : [], approvals);
                }
                catch (Exception failure) when (!streamed && attempt < retries && ModelCalls.IsTransient(failure) && !cancellationToken.IsCancellationRequested)
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task<IReadOnlyList<AITool>> ToolsAsync(NodeExecution execution, IServiceProvider provider, JsonElement config, RunSourceCollector sources, CancellationToken cancellationToken)
        {
            var settings = config.TryGetProperty("toolSettings", out var given) && given.ValueKind == JsonValueKind.Object ? given : ModelCalls.EmptyObject;
            var configured = ModelCalls.Texts(config, "tools")
                .Select(name => JsonSerializer.SerializeToElement(new { name, settings = settings.TryGetProperty(name, out var own) ? own : ModelCalls.EmptyObject }))
                .ToList();
            if (config.TryGetProperty("mcpTools", out var mcp) && mcp.ValueKind == JsonValueKind.Array)
            {
                configured.AddRange(mcp.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object));
            }

            if (configured.Count == 0)
            {
                return [];
            }

            var source = provider.GetService<IAgentToolSource>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "The node names tools, and this host has no tool framework to make them.");
            var user = await execution.Variables.GetAsync(VariableScopes.System, "user_id", cancellationToken).ConfigureAwait(false) is { ValueKind: JsonValueKind.String } named && UserId.TryParse(named.GetString(), out var id) ? id : (UserId?)null;
            return await source.CreateAsync(new AgentToolRequest(ModelCalls.Workspace(execution), execution.Run?.Run, NodeId, configured) { User = user, Sources = sources }, cancellationToken).ConfigureAwait(false);
        }

        private async Task<BoundAgents?> SubAgentsAsync(NodeExecution execution, IServiceProvider provider, JsonElement config, CancellationToken cancellationToken)
        {
            var ids = ModelCalls.Texts(config, "subAgents");
            if (ids.Count == 0)
            {
                return null;
            }

            var directory = provider.GetService<ISubAgentDirectory>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "The node names agents to call, and this host cannot find agents.");
            var agents = new List<SubAgentRef>();
            foreach (var id in ids)
            {
                agents.Add(await directory.FindAsync(id, cancellationToken).ConfigureAwait(false)
                    ?? throw new NodeFailedException(ModelCalls.UnavailableCode, $"The agent '{id}' does not exist, is not published, or you cannot use it."));
            }

            var invoker = provider.GetService<ISubAgentInvoker>()
                ?? (execution.Run is { } run && provider.GetService<IChildRunCoordinator>() is { } children && provider.GetService<IRunQueries>() is { } runs
                    ? new ChildRunSubAgentInvoker(children, runs, run, NodeId)
                    : throw new NodeFailedException(ModelCalls.UnavailableCode, "The node names agents to call, and this run cannot start child runs."));

            var binder = new SubAgentBinder(invoker, execution.Run?.Depth ?? 0, Limits.MaximumDepth);
            return new BoundAgents(binder, binder.Bind(agents));
        }

        // The citations and their sources as the outputs write them, with the ids as text.
        private static object References(CitedAnswer cited) => new
        {
            citations = cited.Citations.Select(span => new { start = span.Start, end = span.End, sources = span.Sources }),
            sources = cited.Sources.Select(source => new
            {
                id = source.Id,
                kind = source.Kind,
                chunkId = source.ChunkId,
                document = source.Document?.ToString(),
                documentName = source.DocumentName,
                dataset = source.Dataset?.ToString(),
                pages = source.Pages,
                score = source.Score,
                sourceUrl = source.SourceUrl,
                text = source.Text,
            }),
        };

        private sealed record BoundAgents(SubAgentBinder Binder, IReadOnlyList<AIFunction> Tools);

        // The conversation before the run's message, as Begin seeded it.
        private static async ValueTask<IReadOnlyList<ChatMessage>> HistoryAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            JsonElement? history;
            try
            {
                history = await execution.Variables.GetAsync(VariableScopes.System, "history", cancellationToken).ConfigureAwait(false);
            }
            catch (VariableNotFoundException)
            {
                return [];
            }

            return history is { ValueKind: JsonValueKind.Array } turns
                ? [.. turns.EnumerateArray()
                    .Select(turn => (Role: Text(turn, "role"), Content: Text(turn, "content")))
                    .Where(turn => turn.Content is { Length: > 0 } && turn.Role is "user" or "assistant")
                    .Select(turn => new ChatMessage(turn.Role == "user" ? ChatRole.User : ChatRole.Assistant, turn.Content))]
                : [];
        }
    }
}

/// <summary>A category: its name, what it covers and examples of it.</summary>
public sealed record CategoryOption(string Name, string? Description, IReadOnlyList<string> Examples)
{
    /// <summary>The category as a model reads it.</summary>
    public string Describe()
    {
        var text = new StringBuilder(Name);
        if (Description is { Length: > 0 })
        {
            text.Append(": ").Append(Description);
        }

        if (Examples.Count > 0)
        {
            text.Append(" Examples: ").Append(string.Join("; ", Examples));
        }

        return text.ToString();
    }
}

/// <summary>
/// Categorize (FR-AGT-016): a model chooses one of the node's categories for a text, with structured output, or a
/// decision model scores each category (at most <see cref="BatchSize"/> to a request, all within
/// <see cref="DecisionTimeout"/>) and the highest wins, the first of equal ones. A category the model does not know,
/// or scores that are all zero, take the <c>default</c> port. Each category is a port; it writes <c>category_name</c>
/// and <c>scores</c>.
/// </summary>
public sealed class CategorizeNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "categorize",
    DisplayName = "Categorize",
    Category = NodeCategory.Agent,
    Description = "Routes by the category a model chooses for a text.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "model":{"type":"string","title":"Model","x-prismrag-resource":"model"},
          "decisionModel":{"type":"string","title":"Decision model","x-prismrag-resource":"model"},
          "query":{"type":"string","title":"Text"},
          "instructions":{"type":"string","title":"Instructions"},
          "categories":{"type":"array","title":"Categories","items":{"type":"object","properties":{
            "name":{"type":"string"},"description":{"type":"string"},"examples":{"type":"array","items":{"type":"string"}}},
            "required":["name"]}}
        },"required":["categories"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    ConfiguredOutputs = "categories",
    OutputValues =
    [
        new NodeValue("category_name", NodeValueTypes.String, "The category chosen, or default."),
        new NodeValue("scores", NodeValueTypes.Object, "Each category's score, with a decision model."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "categorize" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The most categories a decision model scores in one request.</summary>
    public const int BatchSize = 16;

    /// <summary>The code of a decision model that did not score every category in time.</summary>
    public const string TimeoutCode = "categorize.timeout";

    /// <summary>The time a decision model has to score every category.</summary>
    public static TimeSpan DecisionTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var names = Categories(node.Config).Select(category => category.Name).ToList();
        var issues = new List<ValidationIssue>();
        if (names.Count == 0)
        {
            issues.Add(new ValidationIssue("categories", "Give at least one category."));
        }

        if (names.Any(name => name.Length == 0 || name == CanvasEdge.DefaultPort))
        {
            issues.Add(new ValidationIssue("categories", $"Each category has a name, and none is called '{CanvasEdge.DefaultPort}'."));
        }

        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
        {
            issues.Add(new ValidationIssue("categories", "Each category's name is its own."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <summary>The categories of a configuration, in order.</summary>
    public static IReadOnlyList<CategoryOption> Categories(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("categories", out var items) && items.ValueKind == JsonValueKind.Array
            ? [.. items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
                .Select(item => new CategoryOption((Text(item, "name") ?? string.Empty).Trim(), Text(item, "description"), ModelCalls.Texts(item, "examples")))]
            : [];

    /// <summary>The winner of scores: the highest, the first of equal ones; null when every score is zero or less.</summary>
    public static int? Winner(IReadOnlyList<double> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        int? best = null;
        for (var index = 0; index < scores.Count; index++)
        {
            if (scores[index] > 0 && (best is null || scores[index] > scores[best.Value]))
            {
                best = index;
            }
        }

        return best;
    }

    /// <summary>The category a model's answer names: the JSON's <c>category</c>, or the answer itself; null when it names none of them.</summary>
    public static string? Chosen(string answer, IReadOnlyList<CategoryOption> categories)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(categories);
        var named = answer.Trim().Trim('"', '\'', '.', ' ');
        try
        {
            using var document = JsonDocument.Parse(answer);
            if (Text(document.RootElement, "category") is { } category)
            {
                named = category.Trim();
            }
        }
        catch (JsonException)
        {
            // Not JSON: the answer is the name itself.
        }

        return categories.FirstOrDefault(option => string.Equals(option.Name, named, StringComparison.OrdinalIgnoreCase))?.Name;
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor : NodeExecutor
    {
        private readonly IServiceProvider _services;
        private readonly TimeProvider _time;

        public Executor(string executorId, NodeDefinition node, IServiceProvider services)
            : base(executorId, node, services)
        {
            _services = services;
            _time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        }

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            try
            {
                return await CategorizeAsync(execution, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (ModelCalls.AsNodeFailure(failure) is { } nodeFailure)
            {
                throw nodeFailure;
            }
        }

        private async Task<NodeResult> CategorizeAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            var categories = Categories(config);
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            await using var scope = ModelCalls.Scope(_services);
            var resolver = ModelCalls.Resolver(scope.ServiceProvider);
            string? chosen;
            var scores = new Dictionary<string, double>(StringComparer.Ordinal);
            var usage = new NodeUsage(0, 0);
            if (ModelCalls.Model(config, "decisionModel") is { } decision)
            {
                var reranker = await resolver.GetRerankerAsync(decision, new ModelUse("categorize", NodeId) { Requires = ModelCapabilities.Rerank }, cancellationToken).ConfigureAwait(false);
                var scored = await ScoreAsync(reranker, query, categories, cancellationToken).ConfigureAwait(false);
                for (var index = 0; index < categories.Count; index++)
                {
                    scores[categories[index].Name] = scored[index];
                }

                chosen = Winner(scored) is { } winner ? categories[winner].Name : null;
            }
            else
            {
                var client = await resolver.GetChatClientAsync(ModelCalls.Model(config, "model"), new ModelUse("categorize", NodeId) { Requires = ModelCapabilities.Chat }, cancellationToken).ConfigureAwait(false);
                var response = await client.GetResponseAsync(Prompt(config, categories, query), ResponseOptions(categories), cancellationToken).ConfigureAwait(false);
                usage = ModelCalls.Usage(response.Usage);
                chosen = Chosen(response.Text, categories);
            }

            var port = chosen ?? CanvasEdge.DefaultPort;
            return new NodeResult(port)
            {
                Outputs = JsonSerializer.SerializeToElement(new { category_name = port, scores }),
                Usage = usage.TotalTokens > 0 ? usage : null,
            };
        }

        // The scores of the categories in order, a batch of at most BatchSize to a request, all within the timeout.
        private async Task<double[]> ScoreAsync(IReranker reranker, string query, IReadOnlyList<CategoryOption> categories, CancellationToken cancellationToken)
        {
            var scores = new double[categories.Count];
            using var limit = new CancellationTokenSource(DecisionTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            try
            {
                for (var offset = 0; offset < categories.Count; offset += BatchSize)
                {
                    var batch = categories.Skip(offset).Take(BatchSize).Select(category => category.Describe()).ToList();
                    foreach (var score in await reranker.RerankAsync(query, batch, cancellationToken: linked.Token).ConfigureAwait(false))
                    {
                        if (score.Index >= 0 && score.Index < batch.Count)
                        {
                            scores[offset + score.Index] = score.Score;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new NodeFailedException(TimeoutCode, $"The decision model did not score the {categories.Count} categories within {DecisionTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
            }

            return scores;
        }

        private static readonly string[] _required = ["category"];

        private static List<ChatMessage> Prompt(JsonElement config, IReadOnlyList<CategoryOption> categories, string query)
        {
            var system = new StringBuilder("Choose the one category that fits the user's text best. The categories:\n");
            foreach (var category in categories)
            {
                system.Append("- ").Append(category.Describe()).Append('\n');
            }

            if (Text(config, "instructions") is { Length: > 0 } instructions)
            {
                system.Append('\n').Append(instructions).Append('\n');
            }

            system.Append("\nAnswer with JSON: {\"category\": \"<the category's name>\"}.");
            return [new ChatMessage(ChatRole.System, system.ToString()), new ChatMessage(ChatRole.User, query)];
        }

        private static ChatOptions ResponseOptions(IReadOnlyList<CategoryOption> categories) => new()
        {
            Temperature = 0,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new { category = new { type = "string", @enum = categories.Select(category => category.Name).ToArray() } },
                    required = _required,
                    additionalProperties = false,
                }),
                "category"),
        };
    }
}

/// <summary>
/// Retrieval (FR-AGT-012): searches the node's datasets for a text, with any retrieval settings, through the retrieval
/// service. It writes <c>formalized_content</c>, the passages in the knowledge format a model is given, and
/// <c>results</c>; it registers the passages as the run's sources, so that an Agent node after it can cite them. With the
/// source <c>memory</c> it searches memories instead (FR-MEM-007), for the run's end user, and writes what they hold in the
/// same outputs. A search that finds nothing writes empty outputs and is not a failure.
/// </summary>
public sealed class RetrievalNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "retrieval",
    DisplayName = "Retrieval",
    Category = NodeCategory.Agent,
    Description = "Searches datasets for the passages that answer a text.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "query":{"type":"string","title":"Text"},
          "datasets":{"type":"array","title":"Datasets","items":{"type":"string"},"x-prismrag-resource":"dataset"},
          "source":{"type":"string","title":"Search","enum":["datasets","memory"]},
          "memories":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"},
          "memoryTypes":{"type":"array","title":"Memory types","items":{"type":"string","enum":["raw","semantic","episodic","procedural"]}},
          "settings":{"type":"object","title":"Retrieval settings"}
        }}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("formalized_content", NodeValueTypes.String, "The passages as a model is given them, numbered for citations."),
        new NodeValue("results", NodeValueTypes.Array, "The passages with their documents and scores."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "retrieval" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The source that searches memories instead of datasets.</summary>
    public const string MemorySource = "memory";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        if (ModelCalls.RetrievalProblem(node.Config, "settings") is { } problem)
        {
            issues.Add(new ValidationIssue("settings", problem));
        }

        if (MemoryCalls.MemoriesProblem(node.Config, "memories") is { } memories)
        {
            issues.Add(new ValidationIssue("memories", memories));
        }
        else if (Text(node.Config, "source") == MemorySource && ModelCalls.Texts(node.Config, "memories").Count == 0)
        {
            issues.Add(new ValidationIssue("memories", "Choose the memories to search."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            if (Text(config, "source") == MemorySource)
            {
                return await MemoryAsync(execution, config, cancellationToken).ConfigureAwait(false);
            }

            var datasets = ModelCalls.Datasets(config, "datasets");
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            if (datasets.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return Empty;
            }

            await using var scope = ModelCalls.Scope(_services);
            var retrieval = scope.ServiceProvider.GetService<IRetrievalService>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "The retrieval service is not available to this run.");
            var found = await retrieval.RetrieveAsync(new RetrievalRequest(query, datasets) { Settings = ModelCalls.Retrieval(config, "settings") }, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure)
            {
                throw new NodeFailedException(found.Error.Code, found.Error.Message);
            }

            if (found.Value.Chunks.Count == 0)
            {
                return Empty;
            }

            var sources = await CitationRegistry.RegisterAsync(execution.Context, found.Value.Chunks, cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new
            {
                formalized_content = KnowledgeFormatter.Knowledge(sources),
                results = sources.Select(source => new
                {
                    id = source.Id,
                    text = source.Text,
                    chunkId = source.ChunkId,
                    document = source.Document?.ToString(),
                    documentName = source.DocumentName,
                    dataset = source.Dataset?.ToString(),
                    pages = source.Pages,
                    score = source.Score,
                }),
            });
        }

        // The memories searched instead of datasets (FR-MEM-007), with the retrieval settings' top N.
        private async Task<NodeResult> MemoryAsync(NodeExecution execution, JsonElement config, CancellationToken cancellationToken)
        {
            var memories = MemoryCalls.Memories(config, "memories");
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            if (memories.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return Empty;
            }

            var (endUser, _, _) = await MemoryCalls.IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
            var types = ModelCalls.Texts(config, "memoryTypes");
            var top = config.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object ? ModelCalls.Integer(settings, "topN", MemoryQuery.DefaultTopN) : MemoryQuery.DefaultTopN;
            await using var scope = ModelCalls.Scope(_services);
            var hits = await MemoryCalls.SearchAsync(MemoryCalls.Service(scope.ServiceProvider), new MemoryQuery(memories, query) { Types = types.Count == 0 ? null : types, EndUser = endUser, TopN = Math.Clamp(top, 1, 50) }, cancellationToken).ConfigureAwait(false);
            return hits.Count == 0 ? Empty : NodeResult.WithOutputs(new { formalized_content = MemoryFormatter.Format(hits), results = MemoryCalls.Results(hits) });
        }

        private static NodeResult Empty => NodeResult.WithOutputs(new { formalized_content = string.Empty, results = Array.Empty<object>() });
    }
}
