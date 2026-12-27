using System.Text.Json;

namespace PrismRag.Templates.Contracts;

/// <summary>A chunker as the catalogue lists it.</summary>
/// <param name="Id">Its identifier, which a template's <c>stages.chunk.chunker</c> names.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="OptionsSchema">The JSON Schema of its options.</param>
/// <param name="AcceptedBlockTypes">The block types it reads; empty for all.</param>
public sealed record ChunkerCatalogItem(string Id, string DisplayName, JsonElement OptionsSchema, IReadOnlyList<string> AcceptedBlockTypes);

/// <summary>An enricher as the catalogue lists it.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="OptionsSchema">The JSON Schema of its options.</param>
/// <param name="ProducesFields">The chunk fields it writes.</param>
/// <param name="RequiredCapabilities">What its model must be able to do.</param>
public sealed record EnricherCatalogItem(string Id, string DisplayName, JsonElement OptionsSchema, IReadOnlyList<string> ProducesFields, string RequiredCapabilities);

/// <summary>A compiler as the catalogue lists it.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="OptionsSchema">The JSON Schema of its options.</param>
/// <param name="ArtifactKind">What it makes.</param>
/// <param name="Scope"><c>document</c> or <c>dataset</c>.</param>
public sealed record CompilerCatalogItem(string Id, string DisplayName, JsonElement OptionsSchema, string ArtifactKind, string Scope);

/// <summary>The template kinds with their JSON Schemas, and the built-in templates (GET /catalog/templates).</summary>
/// <param name="FormatVersion">The format version this engine writes.</param>
/// <param name="Kinds">Each kind and its schema.</param>
/// <param name="BuiltIn">The built-in templates.</param>
public sealed record TemplateKindsCatalogue(string FormatVersion, IReadOnlyList<TemplateKindSchema> Kinds, IReadOnlyList<TemplateSummaryResponse> BuiltIn);

/// <summary>A template kind and its JSON Schema.</summary>
/// <param name="Kind">The kind's wire name.</param>
/// <param name="Schema">Its schema.</param>
public sealed record TemplateKindSchema(string Kind, JsonElement Schema);

/// <summary>What a template may name in this deployment beyond plugins: strategies, functions, and the host's capabilities.</summary>
/// <param name="Strategies">The registered strategies.</param>
/// <param name="Functions">The supporting functions.</param>
/// <param name="Host">What the host supplies.</param>
public sealed record CapabilitiesCatalogue(IReadOnlyList<StrategyInfo> Strategies, IReadOnlyList<FunctionCatalogueItem> Functions, HostCapabilities Host);
