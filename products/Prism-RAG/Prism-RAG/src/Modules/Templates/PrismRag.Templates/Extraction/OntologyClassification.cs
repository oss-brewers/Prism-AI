using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Extraction;

/// <summary>
/// Classifies a graph extraction's result by an ontology (L04, section 1.5; C4.10): each entity's type is mapped to a
/// declared type by name or alias, or handled by the ontology's rule for an unknown one; each relation is kept only when
/// its type is declared (or the rule keeps unknown ones) and allows the classified types of its two ends; an entity's
/// attributes that the ontology normalises go through their functions. The result is changed in place.
/// </summary>
internal static class OntologyClassification
{
    /// <summary>The code of the warning for an entity or relation the ontology did not allow.</summary>
    public const string DroppedWarning = "ontology.dropped";

    /// <summary>The code of the warning for an attribute its function could not normalise.</summary>
    public const string AttributeWarning = "ontology.attribute";

    /// <summary>What classifying gave: how many types were mapped, how many items dropped, and a failure under <c>fail</c>.</summary>
    internal sealed record Outcome(int Mapped, int Dropped, IReadOnlyList<ExtractionWarning> Warnings, string? Failure);

    /// <summary>Classifies the result's <c>entities</c> and <c>relations</c>.</summary>
    /// <param name="ontology">The ontology.</param>
    /// <param name="result">The extraction's result, of the shape of the target <c>graph</c>.</param>
    /// <param name="normalise">Runs a normalising function on a value; its answer's <c>value</c> replaces the attribute.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<Outcome> ApplyAsync(OntologyModel ontology, JsonObject result, Func<string, JsonNode?, Task<JsonNode?>> normalise, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ontology);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(normalise);
        var mapped = 0;
        var dropped = 0;
        var warnings = new List<ExtractionWarning>();
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (result["entities"] is JsonArray entities)
        {
            foreach (var entity in entities.OfType<JsonObject>().ToList())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var written = Text(entity["type"]);
                var match = ontology.ClassifyEntity(written);
                if (match.Kind == OntologyMatchKind.Failed)
                {
                    return new Outcome(mapped, dropped, warnings, $"an entity of the type '{written}'");
                }

                if (!match.IsKept)
                {
                    entities.Remove(entity);
                    dropped++;
                    warnings.Add(new ExtractionWarning(DroppedWarning, $"The entity '{Text(entity["name"])}' of the type '{written}' was dropped: the ontology has no such type."));
                    continue;
                }

                if (match.Kind is OntologyMatchKind.Alias or OntologyMatchKind.Other)
                {
                    mapped++;
                }

                entity["type"] = match.Type;
                if (Text(entity["name"]) is { } name)
                {
                    types[name.Trim()] = match.Type!;
                }

                if (ontology.Entity(match.Type!) is { } declared && entity["attributes"] is JsonObject attributes)
                {
                    foreach (var attribute in declared.Attributes.Where(attribute => attribute.Normalise is not null && attributes[attribute.Name] is not null))
                    {
                        try
                        {
                            var output = await normalise(attribute.Normalise!, attributes[attribute.Name]!.DeepClone()).ConfigureAwait(false);
                            if (output?["value"] is { } value)
                            {
                                attributes[attribute.Name] = value.DeepClone();
                            }
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            warnings.Add(new ExtractionWarning(AttributeWarning, $"The attribute '{attribute.Name}' of '{Text(entity["name"])}' was kept as written: {exception.Message}"));
                        }
                    }
                }
            }
        }

        if (result["relations"] is JsonArray relations)
        {
            foreach (var relation in relations.OfType<JsonObject>().ToList())
            {
                var from = Text(relation["source"]) ?? Text(relation["from"]);
                var to = Text(relation["target"]) ?? Text(relation["to"]);
                var written = Text(relation["type"]);
                var fromType = from is not null && types.TryGetValue(from.Trim(), out var a) ? a : null;
                var toType = to is not null && types.TryGetValue(to.Trim(), out var b) ? b : null;
                var match = fromType is null || toType is null ? new OntologyMatch(OntologyMatchKind.Dropped, null) : ontology.ClassifyRelation(written, fromType, toType);
                if (match.Kind == OntologyMatchKind.Failed)
                {
                    return new Outcome(mapped, dropped, warnings, $"a relation of the type '{written}'");
                }

                if (!match.IsKept)
                {
                    relations.Remove(relation);
                    dropped++;
                    warnings.Add(new ExtractionWarning(DroppedWarning, fromType is null || toType is null
                        ? $"The relation '{written}' from '{from}' to '{to}' was dropped: an end is not an entity the ontology kept."
                        : $"The relation '{written}' from {fromType} to {toType} was dropped: the ontology does not allow it between them."));
                    continue;
                }

                if (match.Kind is OntologyMatchKind.Alias or OntologyMatchKind.Other && !string.Equals(match.Type, written, StringComparison.Ordinal))
                {
                    mapped++;
                }

                relation["type"] = match.Type;
            }
        }

        return new Outcome(mapped, dropped, warnings, null);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
