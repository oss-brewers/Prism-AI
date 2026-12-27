using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Functions;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Application;

/// <summary>The skill library until C4.6 fills it: no skill.</summary>
internal sealed class EmptySkillLibrary : ISkillLibrary
{
    public Task<SkillInfo?> FindAsync(string reference, CancellationToken cancellationToken) => Task.FromResult<SkillInfo?>(null);
}

/// <summary>
/// The strategies templates may name until C5.1 registers the strategy port's implementations: the seven architectures'
/// strategies by name (ADR-R14), with no section schema of their own yet and what each needs of its datasets.
/// </summary>
internal sealed class DefaultStrategyCatalogue : IStrategyCatalogue
{
    private static readonly JsonElement _anySection = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();

    public IReadOnlyList<StrategyInfo> Strategies { get; } =
    [
        new("naive", _anySection, [], null),
        new("hybrid", _anySection, [], null),
        new("graph", _anySection, ["compiled-graph"], null),
        new("corrective", _anySection, [], null),
        new("agentic", _anySection, [], null),
        new("structured", _anySection, ["row-projection"], null),
        new("wiki", _anySection, [], null),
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

    public IReadOnlyList<FunctionCatalogueItem> Functions() =>
        [.. functions.Functions.Select(function => function.Descriptor).Select(d => new FunctionCatalogueItem(d.Id, d.Version, d.Summary, d.InputSchema.Root, d.OutputSchema.Root, d.Callable, d.ReadsReferenceData, d.Cost.ToString().ToLowerInvariant()))];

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
