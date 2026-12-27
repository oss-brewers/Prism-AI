using PrismRag.Abstractions.Retrieval;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Functions;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Application;

/// <summary>
/// The strategies templates may name (C5.1): those registered through the strategy port, with their section's schema and
/// what they need of their datasets, and those of the seven architectures that arrive with a later package of phase C5,
/// listed as unavailable with when they arrive, so that a template naming one is refused at publication (TPL-633) rather
/// than at its first retrieval.
/// </summary>
internal sealed class DefaultStrategyCatalogue(IEnumerable<IRetrievalStrategy> registered, IEnumerable<PrismRag.Abstractions.Hosting.IAgenticRetriever> retrievers) : IStrategyCatalogue
{
    private static readonly JsonElement _anySection = JsonElement.Parse("""{"type":"object"}""");

    private static readonly (string Id, string[] Requires, string Arrives)[] _planned =
    [
        ("corrective", [], "C5.3"),
        ("graph", ["compiled-graph"], "C5.5"),
        ("agentic", [], "C5.7"),
        ("sql", ["row-projection"], "C5.8"),
    ];

    public IReadOnlyList<StrategyInfo> Strategies { get; } =
    [
        .. registered.GroupBy(strategy => strategy.Descriptor.Id, StringComparer.Ordinal).Select(group => group.First().Descriptor)
            .Select(descriptor => new StrategyInfo(descriptor.Id, descriptor.SettingsSchema.Root.Clone(), Requires(descriptor.Requires),
                descriptor.Requires.HasFlag(StrategyRequirements.HostRetriever) && !retrievers.Any() ? $"The strategy '{descriptor.Id}' needs an agentic retriever from its host, and none is registered in this deployment." : null)),
        .. _planned.Where(plan => !registered.Any(strategy => strategy.Descriptor.Id == plan.Id))
            .Select(plan => new StrategyInfo(plan.Id, _anySection, plan.Requires, $"The strategy '{plan.Id}' arrives with work package {plan.Arrives}.")),
    ];

    private static string[] Requires(StrategyRequirements requires) =>
    [
        .. requires.HasFlag(StrategyRequirements.Graph) ? ["compiled-graph"] : Array.Empty<string>(),
        .. requires.HasFlag(StrategyRequirements.Communities) ? ["communities"] : Array.Empty<string>(),
        .. requires.HasFlag(StrategyRequirements.RowProjection) ? ["row-projection"] : Array.Empty<string>(),
    ];
}

/// <summary>
/// The catalogue routes' answers (L04, section 5; work package C4.3): the loaded plugins with their options' schemas, the
/// template kinds, and what else templates may name. Each answer has an entity tag that changes with what is loaded.
/// </summary>
internal sealed class TemplateCatalogue(PluginDescriptors plugins, IFunctionCatalogue functions, IStrategyCatalogue strategies, HostCapabilities host, ResolvedTemplateCache cache)
{
    public IReadOnlyList<ChunkerCatalogItem> Chunkers() =>
        [.. plugins.Chunkers.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => new ChunkerCatalogItem(d.Id, d.DisplayName, d.OptionsSchema.Root, d.AcceptedBlockTypes))];

    public IReadOnlyList<EnricherCatalogItem> Enrichers() =>
        [.. plugins.Enrichers.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => new EnricherCatalogItem(d.Id, d.DisplayName, d.OptionsSchema.Root, d.ProducesFields, d.RequiredCapabilities.ToString()))];

    public IReadOnlyList<CompilerCatalogItem> Compilers() =>
        [.. plugins.Compilers.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => new CompilerCatalogItem(d.Id, d.DisplayName, d.OptionsSchema.Root, d.ArtifactKind, d.Scope == CompilationScope.Dataset ? "dataset" : "document"))];

    public TemplateKindsCatalogue Kinds() => new(
        TemplateKinds.FormatVersion,
        [.. TemplateKinds.All.Select(kind => new TemplateKindSchema(kind.ToWire(), TemplateSchemas.For(kind)))],
        [.. cache.BuiltIn.GroupBy(template => (template.Kind, template.Name)).Select(group => group.MaxBy(template => template.Version)!)
            .OrderBy(template => template.Kind).ThenBy(template => template.Name, StringComparer.Ordinal)
            .Select(template => new TemplateSummaryResponse(template.Id.ToString(), template.Kind.ToWire(), template.Name,
                template.Document.TryGetProperty("description", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null,
                template.Version, template.Version, false, "builtin", DateTimeOffset.UnixEpoch))]);

    public CapabilitiesCatalogue Capabilities() => new(strategies.Strategies, Functions(), host);

    /// <summary>
    /// The built-in RAG profiles (C5.10), each with its parameters' schema for a designer's form and whether this host can
    /// serve it: a profile is unavailable when its retrieval template's strategy is, or when it needs what the host does not
    /// supply (an agentic retriever, web search). What it needs of its datasets (a graph, communities) is listed, not checked.
    /// </summary>
    public IReadOnlyList<ProfileCatalogItem> Profiles()
    {
        var builtIn = cache.BuiltIn;
        return [.. builtIn.Where(template => template.Kind == TemplateKind.Profile)
            .GroupBy(template => template.Name).Select(group => group.MaxBy(template => template.Version)!)
            .OrderBy(template => template.Name, StringComparer.Ordinal)
            .Select(template =>
            {
                var profile = ProfileModel.From(System.Text.Json.Nodes.JsonNode.Parse(template.Document.GetRawText())!.AsObject());
                var reason = UnavailableReason(profile, builtIn);
                return new ProfileCatalogItem(template.Name, profile.Architecture,
                    template.Document.TryGetProperty("description", out var described) && described.ValueKind == JsonValueKind.String ? described.GetString() : null,
                    profile.Summary, JsonSerializer.SerializeToElement(profile.ParametersSchema), profile.Requires, reason is null, reason);
            })];
    }

    private string? UnavailableReason(ProfileModel profile, IReadOnlyList<ResolvedTemplate> builtIn)
    {
        if (profile.Requires.Contains("HostRetriever", StringComparer.Ordinal) && !host.AgenticRetriever)
        {
            return "It needs an agentic retriever from its host, and none is registered in this deployment.";
        }

        if (profile.Requires.Contains("WebSearch", StringComparer.Ordinal) && !host.WebSearch)
        {
            return "It needs a web search provider, and none is loaded.";
        }

        // The strategy of its retrieval template, when that is a built-in one.
        if (profile.Retrieval is { } reference && TemplateReference.TryParse(reference, out var parsed) && parsed.IsBuiltIn
            && builtIn.FirstOrDefault(template => template.Kind == TemplateKind.Retrieval && template.Name == TemplateReference.BuiltInPrefix + parsed.Name) is { } retrieval
            && retrieval.Document.TryGetProperty("strategy", out var named) && named.GetString() is { } strategy
            && strategies.Strategies.FirstOrDefault(info => info.Id == strategy) is { Unavailable: { } why })
        {
            return why;
        }

        return null;
    }

    /// <summary>The retrieval strategies (C5.1): those registered, and those that arrive later in phase C5, marked unavailable.</summary>
    public IReadOnlyList<StrategyInfo> Strategies() => strategies.Strategies;

    public IReadOnlyList<FunctionCatalogueItem> Functions() =>
        [.. functions.Functions.Select(function => function.Descriptor).Select(d => new FunctionCatalogueItem(d.Id, d.Version, d.Summary, d.InputSchema.Root, d.OutputSchema.Root, d.Callable, d.ReadsReferenceData, JsonNamingPolicy.CamelCase.ConvertName(d.Cost.ToString())))];

    /// <summary>
    /// An entity tag over what is loaded: the plugins with their schemas, the functions, the strategies, the host's
    /// capabilities and the built-in templates. A client keeps its copy while the tag holds.
    /// </summary>
    public string Tag()
    {
        var text = new StringBuilder();
        foreach (var d in plugins.Parsers.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            text.Append("p:").Append(d.Id).Append('@').Append(d.Version).Append(d.OptionsSchema.Root.GetRawText()).Append('\n');
        }

        foreach (var d in plugins.Chunkers.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            text.Append("c:").Append(d.Id).Append(d.OptionsSchema.Root.GetRawText()).Append('\n');
        }

        foreach (var d in plugins.Enrichers.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            text.Append("e:").Append(d.Id).Append(d.OptionsSchema.Root.GetRawText()).Append('\n');
        }

        foreach (var d in plugins.Compilers.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            text.Append("k:").Append(d.Id).Append(d.OptionsSchema.Root.GetRawText()).Append('\n');
        }

        foreach (var f in functions.Functions)
        {
            text.Append("f:").Append(f.Descriptor.Reference).Append('\n');
        }

        foreach (var s in strategies.Strategies)
        {
            text.Append("s:").Append(s.Id).Append(s.Unavailable).Append('\n');
        }

        foreach (var t in cache.BuiltIn)
        {
            text.Append("t:").Append(t.Identity).Append('\n');
        }

        text.Append(host);
        return "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32] + "\"";
    }
}
