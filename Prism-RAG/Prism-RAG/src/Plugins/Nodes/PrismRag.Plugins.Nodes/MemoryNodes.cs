using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.Memory.Contracts;
using ValidationIssue = PrismRag.Abstractions.Common.ValidationIssue;

namespace PrismRag.Plugins.Nodes;

/// <summary>
/// What the nodes that read and write memories share (FR-AGT-029): the memories of a configuration, the memory service in
/// a scope of its own, and who the run is for: the end user (<c>sys.user_id</c>, or the node's own), the agent and the
/// session, which messages are tagged with and per-user memories are searched for.
/// </summary>
internal static class MemoryCalls
{
    /// <summary>The code of a memory the run cannot read or write.</summary>
    public const string FailedCode = "memory.failed";

    /// <summary>The memories of an array property, each written as its id.</summary>
    public static IReadOnlyList<Guid> Memories(JsonElement config, string property)
    {
        var ids = new List<Guid>();
        foreach (var text in ModelCalls.Texts(config, property))
        {
            ids.Add(Guid.TryParse(text, out var id) ? id : throw new NodeFailedException(RunLimits.InputFailedCode, $"'{text}' is not a memory id."));
        }

        return ids;
    }

    /// <summary>The problem of the memories of a configuration, or null.</summary>
    public static string? MemoriesProblem(JsonElement config, string property) =>
        ModelCalls.Texts(config, property).FirstOrDefault(text => !Guid.TryParse(text, out _)) is { } wrong ? $"'{wrong}' is not a memory id." : null;

    /// <summary>The memory service of a scope.</summary>
    public static IMemoryService Service(IServiceProvider provider) =>
        provider.GetService<IMemoryService>() ?? throw new NodeFailedException(ModelCalls.UnavailableCode, "The memories are not available to this run.");

    /// <summary>Who the run is for: the end user the node names or the run's user, the agent, and the session.</summary>
    public static async ValueTask<(string? EndUser, string? AgentId, string? SessionId)> IdentityAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var endUser = FlowNodeFactory.Text(execution.Inputs, "endUser") is { Length: > 0 } named ? named : await SystemAsync(execution, "user_id", cancellationToken).ConfigureAwait(false);
        var session = await SystemAsync(execution, "session_id", cancellationToken).ConfigureAwait(false);
        var agent = execution.Run?.Workflow is { Kind: RunKind.Agent } workflow ? workflow.DefinitionId : null;
        return (endUser, agent, session);
    }

    /// <summary>The settings an Agent node's memories are recalled and written with.</summary>
    public static async ValueTask<MemorySettings?> SettingsAsync(NodeExecution execution, JsonElement config, CancellationToken cancellationToken)
    {
        var memories = Memories(config, "memory");
        if (memories.Count == 0)
        {
            return null;
        }

        var (endUser, agent, session) = await IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
        return new MemorySettings(memories)
        {
            EndUser = endUser,
            AgentId = agent,
            SessionId = session,
            TopN = Math.Clamp(ModelCalls.Integer(config, "memoryTopN", MemoryQuery.DefaultTopN), 1, 50),
            Store = ModelCalls.Flag(config, "memorySave", true),
        };
    }

    /// <summary>The hits of a search as the nodes write them.</summary>
    public static object Results(IReadOnlyList<MemoryHit> hits) =>
        hits.Select(hit => new { id = hit.Id, memory = hit.Memory, type = hit.Type, content = hit.Content, score = hit.Score, at = hit.At });

    /// <summary>Searches the memories, failing the node when the search fails.</summary>
    public static async Task<IReadOnlyList<MemoryHit>> SearchAsync(IMemoryService service, MemoryQuery query, CancellationToken cancellationToken)
    {
        var found = await service.SearchAsync(query, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? found.Value : throw new NodeFailedException(found.Error.Code, found.Error.Message);
    }

    /// <summary>Writes messages to each memory, failing the node when a write fails; answers the ids of the messages.</summary>
    public static async Task<IReadOnlyList<Guid>> WriteAsync(IMemoryService service, IReadOnlyList<Guid> memories, IReadOnlyList<MemoryMessageInput> messages, CancellationToken cancellationToken)
    {
        var written = new List<Guid>();
        foreach (var memory in memories)
        {
            var result = await service.WriteAsync(memory, messages, cancellationToken).ConfigureAwait(false);
            written.AddRange(result.IsSuccess ? result.Value.Messages : throw new NodeFailedException(result.Error.Code, result.Error.Message));
        }

        return written;
    }

    private static async ValueTask<string?> SystemAsync(NodeExecution execution, string key, CancellationToken cancellationToken) =>
        await execution.Variables.GetAsync(VariableScopes.System, key, cancellationToken).ConfigureAwait(false) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}

/// <summary>
/// Memory read (FR-AGT-029, FR-MEM-007): searches memories for a text (the run's query unless it names one) with hybrid
/// retrieval, of the types and the number it asks for, for the run's end user. It writes <c>formalized_content</c>, the
/// memories as a model is given them, and <c>results</c>. A search that finds nothing writes empty outputs.
/// </summary>
public sealed class MemoryReadNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Memory read",
    Category = NodeCategory.Agent,
    Description = "Searches memories for what was said or learnt before.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "memories":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"},
          "query":{"type":"string","title":"Text"},
          "types":{"type":"array","title":"Types","items":{"type":"string","enum":["raw","semantic","episodic","procedural"]}},
          "topN":{"type":"integer","title":"Results","minimum":1,"maximum":50},
          "endUser":{"type":"string","title":"End user"}
        },"required":["memories"],"additionalProperties":false}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("formalized_content", NodeValueTypes.String, "The memories as a model is given them."),
        new NodeValue("results", NodeValueTypes.Array, "The memories found, with their types and scores."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "memory" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "memory-read";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        if (MemoryCalls.MemoriesProblem(node.Config, "memories") is { } problem)
        {
            issues.Add(new ValidationIssue("memories", problem));
        }
        else if (ModelCalls.Texts(node.Config, "memories").Count == 0)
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
            var memories = MemoryCalls.Memories(config, "memories");
            var query = await ModelCalls.QueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            if (memories.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return Empty;
            }

            var (endUser, _, _) = await MemoryCalls.IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
            var types = ModelCalls.Texts(config, "types");
            await using var scope = ModelCalls.Scope(_services);
            var hits = await MemoryCalls.SearchAsync(MemoryCalls.Service(scope.ServiceProvider), new MemoryQuery(memories, query)
            {
                Types = types.Count == 0 ? null : types,
                EndUser = endUser,
                TopN = Math.Clamp(ModelCalls.Integer(config, "topN", MemoryQuery.DefaultTopN), 1, 50),
            }, cancellationToken).ConfigureAwait(false);
            return hits.Count == 0 ? Empty : NodeResult.WithOutputs(new { formalized_content = MemoryFormatter.Format(hits), results = MemoryCalls.Results(hits) });
        }

        private static NodeResult Empty => NodeResult.WithOutputs(new { formalized_content = string.Empty, results = Array.Empty<object>() });
    }
}

/// <summary>
/// Memory write (FR-AGT-029, FR-MEM-006): writes a message (its text a template) to memories as the user's or the
/// assistant's, tagged with the run's end user, agent and session. The write returns at once; the memories extract its
/// items in the background. It writes <c>messages</c>, the ids of the messages kept.
/// </summary>
public sealed class MemoryWriteNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Memory write",
    Category = NodeCategory.Agent,
    Description = "Saves a message to memories, which learn from it in the background.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "memories":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"},
          "content":{"type":"string","title":"Text"},
          "role":{"type":"string","title":"Said by","enum":["user","assistant"]},
          "endUser":{"type":"string","title":"End user"}
        },"required":["memories","content"],"additionalProperties":false}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("messages", NodeValueTypes.Array, "The ids of the messages kept.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "memory" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "memory-write";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        if (MemoryCalls.MemoriesProblem(node.Config, "memories") is { } problem)
        {
            issues.Add(new ValidationIssue("memories", problem));
        }
        else if (ModelCalls.Texts(node.Config, "memories").Count == 0)
        {
            issues.Add(new ValidationIssue("memories", "Choose the memories to write to."));
        }

        if (string.IsNullOrWhiteSpace(Text(node.Config, "content")))
        {
            issues.Add(new ValidationIssue("content", "Say what to save."));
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
            var memories = MemoryCalls.Memories(config, "memories");
            var content = Text(config, "content");
            if (memories.Count == 0 || string.IsNullOrWhiteSpace(content))
            {
                return NodeResult.WithOutputs(new { messages = Array.Empty<Guid>() });
            }

            var (endUser, agent, session) = await MemoryCalls.IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
            var role = Text(config, "role") is MemoryRoles.Assistant ? MemoryRoles.Assistant : MemoryRoles.User;
            await using var scope = ModelCalls.Scope(_services);
            var written = await MemoryCalls.WriteAsync(MemoryCalls.Service(scope.ServiceProvider), memories,
                [new MemoryMessageInput(role, content) { EndUser = endUser, AgentId = agent, SessionId = session }], cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new { messages = written });
        }
    }
}
