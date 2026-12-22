using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Agents;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;

namespace PrismRag.Agents.Application;

/// <summary>
/// The templates the platform ships (FR-AGT-002): one JSON file per template and locale under <c>Templates/</c>, embedded
/// in the assembly, holding its slug, locale, title, description, category and canvas. The migrator seeds them into
/// <c>agent_templates</c> on every run, so that a release's templates replace the previous release's.
/// </summary>
internal static class AgentTemplates
{
    private const string ResourcePrefix = "PrismRag.Agents.Templates.";

    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The templates embedded in the assembly, in the order of their resources' names.</summary>
    /// <exception cref="InvalidOperationException">A template is not a template of an agent canvas.</exception>
    public static IReadOnlyList<AgentTemplate> Load()
    {
        var assembly = typeof(AgentTemplates).Assembly;
        var templates = new List<AgentTemplate>();
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var file = JsonSerializer.Deserialize<TemplateFile>(stream, _options) ?? throw new InvalidOperationException($"The template {name} is empty.");
            var canvas = AgentCanvas.Read(file.Canvas.GetRawText());
            if (canvas.IsFailure)
            {
                throw new InvalidOperationException($"The template {name} is not an agent canvas: {canvas.Error.Message}");
            }

            var draft = AgentCanvas.Draft(canvas.Value);
            templates.Add(new AgentTemplate(file.Slug, file.Locale, file.Title, file.Description, file.Category, draft.Kind, draft.Json));
        }

        return templates;
    }

    /// <summary>Adds the templates that are missing and refreshes the others; applying it again changes nothing. Returns how many rows it wrote.</summary>
    public static async Task<int> SeedAsync(AgentsDbContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var existing = await context.Templates.ToDictionaryAsync(template => (template.Slug, template.Locale), cancellationToken).ConfigureAwait(false);
        foreach (var seed in Load())
        {
            if (existing.TryGetValue((seed.Slug, seed.Locale), out var row))
            {
                row.Refresh(seed);
            }
            else
            {
                context.Templates.Add(seed);
            }
        }

        return await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record TemplateFile(string Slug, string Locale, string Title, string? Description, string Category, JsonElement Canvas);
}

/// <summary>The templates, in one locale: the one asked for where a template has it, English otherwise.</summary>
internal sealed record ListTemplatesQuery(string? Locale, string? Category) : IQuery<IReadOnlyList<AgentTemplateDto>>;

internal sealed class ListTemplatesHandler(AgentsDbContext context) : IQueryHandler<ListTemplatesQuery, IReadOnlyList<AgentTemplateDto>>
{
    public async Task<Result<IReadOnlyList<AgentTemplateDto>>> HandleAsync(ListTemplatesQuery query, CancellationToken cancellationToken)
    {
        var rows = context.Templates.AsNoTracking();
        if (query.Category is { Length: > 0 } category)
        {
            rows = rows.Where(template => template.Category == category);
        }

        var locale = query.Locale is { Length: > 0 } asked ? asked : "en";
        var all = await rows.Where(template => template.Locale == locale || template.Locale == "en").ToListAsync(cancellationToken).ConfigureAwait(false);
        return all.GroupBy(template => template.Slug, StringComparer.Ordinal)
            .Select(group => group.OrderBy(template => template.Locale == locale ? 0 : 1).First())
            .OrderBy(template => template.Category, StringComparer.Ordinal).ThenBy(template => template.Title, StringComparer.Ordinal)
            .Select(template => new AgentTemplateDto(template.Slug, template.Title, template.Description, template.Category, template.Locale, template.Kind))
            .ToList();
    }
}

/// <summary>The node types of the catalogue (design document 04, section 4), those a canvas of one kind may use when it is given.</summary>
internal sealed record NodeCatalogQuery(string? Kind) : IQuery<IReadOnlyList<NodeCatalogItem>>;

internal sealed class NodeCatalogHandler(NodeCatalog catalog) : IQueryHandler<NodeCatalogQuery, IReadOnlyList<NodeCatalogItem>>
{
    public Task<Result<IReadOnlyList<NodeCatalogItem>>> HandleAsync(NodeCatalogQuery query, CancellationToken cancellationToken)
    {
        IEnumerable<IWorkflowNodeFactory> factories;
        switch (query.Kind)
        {
            case null or "":
                factories = catalog.Factories;
                break;
            case "agent":
                factories = catalog.For(CanvasKind.Agent);
                break;
            case "pipeline":
                factories = catalog.For(CanvasKind.Pipeline);
                break;
            default:
                return Task.FromResult<Result<IReadOnlyList<NodeCatalogItem>>>(new ValidationError("kind", "The kind is 'agent' or 'pipeline'."));
        }

        IReadOnlyList<NodeCatalogItem> items = [.. factories
            .Where(factory => !(factory.Descriptor.UiHints.TryGetValue(DebugSeedNodeFactory.HiddenHint, out var hidden) && hidden == "true"))
            .Select(factory => Item(factory.Descriptor)).OrderBy(item => item.TypeId, StringComparer.Ordinal)];
        return Task.FromResult<Result<IReadOnlyList<NodeCatalogItem>>>(Result.Success(items));
    }

    private static NodeCatalogItem Item(NodeDescriptor descriptor) => new(
        descriptor.TypeId,
        descriptor.DisplayName,
        descriptor.Category switch
        {
            NodeCategory.Agent => "agent",
            NodeCategory.Ingestion => "ingestion",
            _ => "shared",
        },
        descriptor.Description,
        descriptor.ConfigSchema.Root.Clone(),
        [.. descriptor.Outputs.Select(port => new NodePortDto(port.Name, port.DataType))],
        [.. descriptor.OutputValues.Select(value => new NodeValueDto(value.Name, value.Type, value.Description))],
        descriptor.BodyScope,
        [.. descriptor.BodyValues.Select(value => new NodeValueDto(value.Name, value.Type, value.Description))],
        descriptor.RequestPorts,
        descriptor.Repeatable,
        descriptor.UiHints)
    {
        Inputs = [.. descriptor.Inputs.Select(port => new NodePortDto(port.Name, port.DataType) { AllowsMultiple = port.AllowsMultiple })],
        ConfiguredOutputs = descriptor.ConfiguredOutputs,
        ConfiguredValues = descriptor.ConfiguredValues,
    };
}

/// <summary>The tools of the catalogue (FR-TOOL-001): every tool the enabled plugins provide.</summary>
internal sealed record ToolCatalogQuery : IQuery<IReadOnlyList<ToolCatalogItem>>;

internal sealed class ToolCatalogHandler(IEnumerable<IAgentToolProvider> providers) : IQueryHandler<ToolCatalogQuery, IReadOnlyList<ToolCatalogItem>>
{
    public Task<Result<IReadOnlyList<ToolCatalogItem>>> HandleAsync(ToolCatalogQuery query, CancellationToken cancellationToken)
    {
        IReadOnlyList<ToolCatalogItem> items = [.. providers.SelectMany(provider => provider.Describe())
            .Select(tool => new ToolCatalogItem(tool.Name, tool.Description, tool.ParameterSchema.Root.Clone(), tool.SettingsSchema.Root.Clone(), tool.CredentialKinds, tool.HasSideEffects, tool.RequiresApprovalByDefault))
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)];
        return Task.FromResult<Result<IReadOnlyList<ToolCatalogItem>>>(Result.Success(items));
    }
}
