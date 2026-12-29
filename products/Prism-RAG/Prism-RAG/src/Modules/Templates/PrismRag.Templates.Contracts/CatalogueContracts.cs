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

/// <summary>An entity type of an ontology, as the catalogue lists it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is.</param>
/// <param name="Aliases">The other names it is found by.</param>
/// <param name="Attributes">Its attributes' names.</param>
public sealed record OntologyEntityItem(string Name, string? Description, IReadOnlyList<string> Aliases, IReadOnlyList<string> Attributes);

/// <summary>A relation type of an ontology, as the catalogue lists it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="From">The entity types it starts at; any when empty.</param>
/// <param name="To">The entity types it ends at; any when empty.</param>
/// <param name="Symmetric">Whether it holds both ways.</param>
public sealed record OntologyRelationItem(string Name, IReadOnlyList<string> From, IReadOnlyList<string> To, bool Symmetric);

/// <summary>An ontology a template may name (<c>GET /catalog/ontologies</c>, C4.10): a built-in one or the tenant's current version.</summary>
/// <param name="Reference">Its reference, such as <c>builtin/legal@1</c> or <c>contracts@3</c>.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>.</param>
/// <param name="Description">What it is for.</param>
/// <param name="BuiltIn">Whether it is built in.</param>
/// <param name="EntityTypes">Its entity types.</param>
/// <param name="RelationTypes">Its relation types.</param>
public sealed record OntologyCatalogueItem(string Reference, string Identity, string? Description, bool BuiltIn, IReadOnlyList<OntologyEntityItem> EntityTypes, IReadOnlyList<OntologyRelationItem> RelationTypes);
