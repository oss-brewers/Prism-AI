using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>Turns canvas JSON into an agent's draft, and a draft into its checklist.</summary>
internal static class AgentCanvas
{
    /// <summary>The canvas of a new blank agent: a conversational Begin and nothing else.</summary>
    public const string Blank = """{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin","config":{"mode":"conversational"}}],"edges":[]}""";

    /// <summary>The document of canvas JSON, upgraded to the current schema; an error when it is not an agent canvas.</summary>
    public static Result<CanvasDocument> Read(string json)
    {
        CanvasDocument document;
        try
        {
            document = CanvasSerializer.Deserialize(json);
        }
        catch (CanvasFormatException failure)
        {
            return new ValidationError([new("canvas", failure.Message)], AgentsErrors.DraftInvalid);
        }

        return document.Kind == CanvasKind.Agent
            ? document
            : new ValidationError([new("canvas", "An agent's canvas is of the kind 'agent'.")], AgentsErrors.DraftInvalid);
    }

    /// <summary>A document as an agent's draft: its canonical JSON, its hash and the kind its Begin mode gives.</summary>
    public static AgentDraft Draft(CanvasDocument document) =>
        new(CanvasSerializer.Serialize(document), CanvasSerializer.DefinitionHash(document), KindOf(document));

    /// <summary>The kind of an agent from its Begin mode.</summary>
    public static string KindOf(CanvasDocument document) => ReferenceValidator.BeginMode(document) switch
    {
        BeginModes.Task => AgentKinds.Task,
        BeginModes.Webhook => AgentKinds.Webhook,
        _ => AgentKinds.Conversational,
    };

    /// <summary>The checklist of a document: the validator's rules and the resources it names in the workspace.</summary>
    public static async Task<ChecklistDto> ChecklistAsync(CanvasDocument document, WorkspaceId workspace, NodeCatalog catalog, ICanvasResourceChecker resources, CancellationToken cancellationToken)
    {
        var issues = await new CanvasValidator(catalog).ValidateAsync(document, workspace, resources, cancellationToken).ConfigureAwait(false);
        return new ChecklistDto(
            [.. issues.Select(issue => new ChecklistItemDto(issue.NodeId, issue.Severity == IssueSeverity.Error ? "error" : "warning", issue.Code, issue.Message))],
            issues.Any(issue => issue.Severity == IssueSeverity.Error));
    }
}

/// <summary>
/// The resources a canvas names, found through the schemas of its nodes' types: a field marked
/// <c>"x-prismrag-resource": "model"</c>, <c>"dataset"</c>, <c>"tool"</c> or <c>"credential"</c> holds a reference to one
/// (a text, or an array of them), and every secret environment variable stands for a credential.
/// </summary>
internal static class CanvasResources
{
    /// <summary>The schema keyword that marks a field as a reference to a resource.</summary>
    public const string Keyword = "x-prismrag-resource";

    public const string Model = "model";

    public const string Dataset = "dataset";

    public const string Tool = "tool";

    public const string Credential = "credential";

    /// <summary>A node whose type runs code in the sandbox; its value is the type.</summary>
    public const string Sandbox = "sandbox";

    /// <summary>A skill space (FR-TOOL-030).</summary>
    public const string SkillSpace = "skill_space";

    /// <summary>One reference: the node, the kind of resource, and the value.</summary>
    public sealed record Reference(string NodeId, string Kind, string Value);

    /// <summary>The references of a document, its container bodies included.</summary>
    public static IReadOnlyList<Reference> Find(CanvasDocument document, NodeCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        var found = new List<Reference>();
        Walk(document.Graph, catalog, found);
        found.AddRange(document.Variables.Environment.Where(variable => variable.Secret).Select(variable => new Reference(string.Empty, Credential, variable.Key)));
        return found;
    }

    /// <summary>A document with every reference of a kind mapped through the function; a value it maps to null stays as it is.</summary>
    public static CanvasDocument Map(CanvasDocument document, NodeCatalog catalog, string kind, Func<string, string?> map)
    {
        var root = JsonNode.Parse(CanvasSerializer.Serialize(document))!.AsObject();
        MapGraph(root, catalog, kind, map);
        return CanvasSerializer.Deserialize(root.ToJsonString());
    }

    private static void Walk(CanvasGraph graph, NodeCatalog catalog, List<Reference> found)
    {
        foreach (var node in graph.Nodes)
        {
            if (catalog.Find(node.Type, CanvasKind.Agent) is { } factory)
            {
                Values(node.Config, factory.Descriptor.ConfigSchema.Root, (kind, value) => found.Add(new Reference(node.Id, kind, value)));
                if (factory.Descriptor.RequiresSandbox)
                {
                    found.Add(new Reference(node.Id, Sandbox, node.Type));
                }
            }

            if (node.Body is { } body)
            {
                Walk(body, catalog, found);
            }
        }
    }

    private static void Values(JsonElement value, JsonElement schema, Action<string, string> add)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty(Keyword, out var marked) && marked.ValueKind == JsonValueKind.String)
        {
            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
            {
                add(marked.GetString()!, text);
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String))
                {
                    add(marked.GetString()!, item.GetString()!);
                }
            }

            return;
        }

        if (value.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (properties.TryGetProperty(property.Name, out var inner))
                {
                    Values(property.Value, inner, add);
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
        {
            foreach (var item in value.EnumerateArray())
            {
                Values(item, items, add);
            }
        }
    }

    private static void MapGraph(JsonObject graph, NodeCatalog catalog, string kind, Func<string, string?> map)
    {
        if (graph["nodes"] is not JsonArray nodes)
        {
            return;
        }

        foreach (var node in nodes.OfType<JsonObject>())
        {
            if (node["type"]?.GetValue<string>() is { } type && catalog.Find(type, CanvasKind.Agent) is { } factory && node["config"] is JsonNode config)
            {
                node["config"] = MapValue(config, factory.Descriptor.ConfigSchema.Root, kind, map);
            }

            if (node["body"] is JsonObject body)
            {
                MapGraph(body, catalog, kind, map);
            }
        }
    }

    private static JsonNode? MapValue(JsonNode? value, JsonElement schema, string kind, Func<string, string?> map)
    {
        if (value is null || schema.ValueKind != JsonValueKind.Object)
        {
            return value;
        }

        if (schema.TryGetProperty(Keyword, out var marked) && marked.ValueKind == JsonValueKind.String)
        {
            if (marked.GetString() != kind)
            {
                return value;
            }

            return value switch
            {
                JsonValue text when text.TryGetValue<string>(out var reference) => JsonValue.Create(map(reference) ?? reference),
                JsonArray array => new JsonArray([.. array.Select(item => item is JsonValue entry && entry.TryGetValue<string>(out var reference) ? JsonValue.Create(map(reference) ?? reference) : item?.DeepClone())]),
                _ => value,
            };
        }

        if (value is JsonObject obj && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in obj.Select(property => property.Key).ToList())
            {
                if (properties.TryGetProperty(name, out var inner))
                {
                    obj[name] = MapValue(obj[name]?.DeepClone(), inner, kind, map);
                }
            }
        }
        else if (value is JsonArray array && schema.TryGetProperty("items", out var items))
        {
            for (var index = 0; index < array.Count; index++)
            {
                array[index] = MapValue(array[index]?.DeepClone(), items, kind, map);
            }
        }

        return value;
    }
}

/// <summary>
/// The resource checks of the checklist (<see cref="ICanvasResourceChecker"/>): every model a canvas names exists in the
/// workspace, every dataset exists and the caller may read it, and every tool is in the catalogue. Credentials are the
/// tool credentials of WP-6.8, which checks them.
/// </summary>
internal sealed class CanvasResourceChecker(NodeCatalog catalog, IModelResolver models, IDatasetDirectory datasets, IEnumerable<IAgentToolProvider> tools, ISandboxAccess? sandboxes = null, AgentsDbContext? context = null) : ICanvasResourceChecker
{
    /// <summary>A reference the workspace cannot satisfy, and why.</summary>
    public sealed record Problem(CanvasResources.Reference Reference, string Code, string Message);

    public async ValueTask<IReadOnlyList<ValidationIssue>> CheckAsync(CanvasDocument document, WorkspaceId workspace, CancellationToken cancellationToken) =>
        [.. (await ProblemsAsync(document, cancellationToken).ConfigureAwait(false)).Select(problem => new ValidationIssue(problem.Reference.NodeId, IssueSeverity.Error, problem.Code, problem.Message))];

    /// <summary>The model, dataset and tool references of a document that the workspace cannot satisfy.</summary>
    public async Task<IReadOnlyList<Problem>> ProblemsAsync(CanvasDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var references = CanvasResources.Find(document, catalog);
        var problems = new List<Problem>();
        foreach (var model in references.Where(reference => reference.Kind == CanvasResources.Model))
        {
            if (await ModelProblemAsync(model.Value, cancellationToken).ConfigureAwait(false) is { } problem)
            {
                problems.Add(new Problem(model, CanvasIssueCodes.ModelMissing, problem));
            }
        }

        var named = references.Where(reference => reference.Kind == CanvasResources.Dataset).ToList();
        var ids = named.Select(reference => DatasetId.TryParse(reference.Value, out var id) ? id : (DatasetId?)null).OfType<DatasetId>().Distinct().ToList();
        var readable = (await datasets.NamesAsync(ids, cancellationToken).ConfigureAwait(false)).Select(dataset => dataset.Id).ToHashSet();
        problems.AddRange(named.Where(reference => !DatasetId.TryParse(reference.Value, out var id) || !readable.Contains(id))
            .Select(reference => new Problem(reference, CanvasIssueCodes.DatasetMissing, $"The dataset '{reference.Value}' does not exist, or you cannot read it.")));

        var known = KnownTools();
        problems.AddRange(references.Where(reference => reference.Kind == CanvasResources.Tool && !known.ContainsKey(reference.Value))
            .Select(reference => new Problem(reference, CanvasIssueCodes.ToolMissing, $"The tool '{reference.Value}' is not in the catalogue; enable the plugin that provides it.")));

        // Every skill space a node names is one of the workspace's (FR-TOOL-030).
        var spaces = references.Where(reference => reference.Kind == CanvasResources.SkillSpace).ToList();
        if (spaces.Count > 0 && context is not null)
        {
            var spaceIds = spaces.Select(reference => Guid.TryParse(reference.Value, out var id) ? id : Guid.Empty).Distinct().ToList();
            var existing = (await context.SkillSpaces.AsNoTracking().Where(space => spaceIds.Contains(space.Id)).Select(space => space.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            problems.AddRange(spaces.Where(reference => !Guid.TryParse(reference.Value, out var id) || !existing.Contains(id))
                .Select(reference => new Problem(reference, CanvasIssueCodes.SkillSpaceMissing, $"The skill space '{reference.Value}' is not in the workspace.")));
        }

        // A node or a tool that runs code needs the operator's sandbox (FR-TOOL-022).
        var coded = references.Where(reference => reference.Kind == CanvasResources.Sandbox
            || (reference.Kind == CanvasResources.Tool && known.TryGetValue(reference.Value, out var tool) && tool.RequiresSandbox)).ToList();
        if (coded.Count > 0 && (sandboxes is null || await sandboxes.GetAsync(cancellationToken).ConfigureAwait(false) is null))
        {
            problems.AddRange(coded.Select(reference => new Problem(reference, CanvasIssueCodes.SandboxMissing,
                $"'{reference.Value}' runs code, and no code sandbox is configured: a platform administrator selects one under Administration, Sandbox.")));
        }

        return problems;
    }

    private Dictionary<string, ToolDescriptor> KnownTools() =>
        tools.SelectMany(provider => provider.Describe()).GroupBy(tool => tool.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    // Why a model cannot be used, or null when it can.
    private async Task<string?> ModelProblemAsync(string text, CancellationToken cancellationToken)
    {
        if (!ModelRef.TryParse(text, out var reference))
        {
            return $"'{text}' is not a model reference: write it as model@instance@provider.";
        }

        try
        {
            await models.DescribeAsync(reference, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ModelResolutionException failure)
        {
            return $"The model {reference} cannot be used: {failure.Message}";
        }
    }
}

/// <summary>
/// Where the canvas of an agent run comes from (<see cref="IRunDefinitionSource"/>): the version whose definition hash the
/// run was started with, or the draft when that is its hash, for a test run, or a node run alone (WP-6.4).
/// </summary>
internal sealed class AgentDefinitionSource(IServiceScopeFactory scopes, DebugCanvases debugCanvases) : IRunDefinitionSource
{
    public RunKind Kind => RunKind.Agent;

    public async ValueTask<CanvasDocument?> FindAsync(WorkflowRef workflow, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (!AgentId.TryParse(workflow.DefinitionId, out var agentId))
        {
            return null;
        }

        if (debugCanvases.Find(workflow.VersionHash) is { } debug)
        {
            return debug;
        }

        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
            var version = await context.Versions.AsNoTracking()
                .Where(found => found.AgentId == agentId && found.DefinitionHash == workflow.VersionHash)
                .Select(found => found.Definition)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var definition = version ?? await context.Agents.AsNoTracking().Live()
                .Where(agent => agent.Id == agentId && agent.DraftHash == workflow.VersionHash)
                .Select(agent => agent.Draft)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return definition is null ? null : CanvasSerializer.Deserialize(definition);
        }
    }
}

/// <summary>
/// The agents an Agent node may call as tools (FR-AGT-011): an agent of the run's workspace, not deleted, by the
/// version it has published. A sub-agent always runs its published version; a draft is never called.
/// </summary>
internal sealed class SubAgentDirectory(AgentsDbContext context) : ISubAgentDirectory
{
    public async Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken)
    {
        if (!AgentId.TryParse(agentId, out var id) || await Agents.FindAsync(context, id, cancellationToken).ConfigureAwait(false) is not { PublishedVersion: { } number } agent)
        {
            return null;
        }

        var hash = await context.Versions.AsNoTracking()
            .Where(version => version.AgentId == id && version.Number == number)
            .Select(version => version.DefinitionHash)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return hash is null ? null : new SubAgentRef(id.ToString(), agent.Name, agent.Description ?? string.Empty, new WorkflowRef(id.ToString(), hash, RunKind.Agent));
    }
}
