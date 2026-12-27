using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Templates.Contracts;

/// <summary>A profile to apply to a dataset (L10, section 3.1; C5.10).</summary>
/// <param name="Profile">The profile's reference, such as <c>builtin/graph</c>.</param>
/// <param name="Parameters">The parameters, against the profile's schema; a parameter left out takes its default.</param>
/// <param name="DryRun">Whether to say what would be done and do nothing.</param>
public sealed record ApplyProfileRequest(string Profile, JsonObject? Parameters = null, bool DryRun = false);

/// <summary>A template a profile's application uses: the profile's own, or a tenant template that extends it with the parameters' values.</summary>
/// <param name="Kind">The template's kind.</param>
/// <param name="Reference">The reference the dataset or a request names it by.</param>
/// <param name="Created">Whether the application published it (a dry run: would publish it).</param>
/// <param name="Overrides">The values the parameters set in it, by pointer; empty for the profile's own.</param>
public sealed record AppliedTemplate(string Kind, string Reference, bool Created, IReadOnlyDictionary<string, JsonNode?> Overrides);

/// <summary>What applying a profile did, or would do in a dry run (C5.10).</summary>
/// <param name="Profile">The profile's reference.</param>
/// <param name="DryRun">Whether it was a dry run.</param>
/// <param name="Templates">The templates it uses.</param>
/// <param name="IngestionPins">The dataset's ingestion pins it set, in order.</param>
/// <param name="AffectedDocuments">How many documents' configuration the pins changed; null in a dry run.</param>
/// <param name="Retrieval">The retrieval template answers and retrieval name to retrieve by the profile's architecture.</param>
/// <param name="Findings">Why it could not be applied; empty when it was.</param>
public sealed record ProfileApplyResponse(string Profile, bool DryRun, IReadOnlyList<AppliedTemplate> Templates, IReadOnlyList<string> IngestionPins, int? AffectedDocuments, string? Retrieval, IReadOnlyList<TemplateFinding> Findings);

/// <summary>A profile of the catalogue (C5.10): what a designer shows, with a form drawn from its parameters' schema.</summary>
/// <param name="Name">Its reference.</param>
/// <param name="Architecture">Its RAG architecture.</param>
/// <param name="Description">What it does.</param>
/// <param name="Summary">A line for a card.</param>
/// <param name="Parameters">The JSON Schema of its parameters.</param>
/// <param name="Requires">What the datasets and the host must offer.</param>
/// <param name="Available">Whether this host can serve it.</param>
/// <param name="Unavailable">Why not, when it cannot.</param>
public sealed record ProfileCatalogItem(string Name, string Architecture, string? Description, string? Summary, JsonElement Parameters, IReadOnlyList<string> Requires, bool Available, string? Unavailable);
