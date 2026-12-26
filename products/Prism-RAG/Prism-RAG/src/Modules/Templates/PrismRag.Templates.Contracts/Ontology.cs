using System.Text;
using System.Text.Json.Nodes;

namespace PrismRag.Templates.Contracts;

/// <summary>A finding about a template, with its code, where it is (a JSON Pointer) and what to do (L04, section 5).</summary>
/// <param name="Code">The rule's code, such as <c>TPL-641</c>.</param>
/// <param name="Pointer">Where in the document, as a JSON Pointer.</param>
/// <param name="Message">What is wrong.</param>
public sealed record TemplateFinding(string Code, string Pointer, string Message)
{
    /// <summary>How to fix it, when that is not obvious from the message.</summary>
    public string? Fix { get; init; }

    /// <summary>Whether it stops publication (an error) or only informs (a warning).</summary>
    public bool IsError { get; init; } = true;
}

/// <summary>What an ontology does with a type that it does not declare (L04, section 1.5).</summary>
public enum UnknownEntityRule
{
    /// <summary>Map it to a declared type through the aliases, else drop the entity and count it. The default.</summary>
    MapOrDrop = 0,

    /// <summary>Map it through the aliases, else keep it under the type <c>Other</c>.</summary>
    KeepAsOther = 1,

    /// <summary>Fail the extraction.</summary>
    Fail = 2,
}

/// <summary>What an ontology does with a relation type that it does not declare.</summary>
public enum UnknownRelationRule
{
    /// <summary>Drop the relation and count it. The default.</summary>
    Drop = 0,

    /// <summary>Keep it as written.</summary>
    Keep = 1,

    /// <summary>Fail the extraction.</summary>
    Fail = 2,
}

/// <summary>An attribute of an entity type.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type: <c>string</c>, <c>number</c>, <c>integer</c>, <c>boolean</c> or <c>date</c>.</param>
/// <param name="Description">What it is, for the model.</param>
/// <param name="Normalise">A function reference that normalises its value, such as <c>dates.normalise@1</c>.</param>
public sealed record OntologyAttribute(string Name, string Type, string? Description = null, string? Normalise = null);

/// <summary>An entity type of a domain.</summary>
/// <param name="Name">Its name, such as <c>Supplier</c>.</param>
/// <param name="Description">What it is, for the model.</param>
/// <param name="Aliases">Other names a model may give it.</param>
/// <param name="Examples">Examples, for the model.</param>
/// <param name="Attributes">Its attributes.</param>
public sealed record OntologyEntityType(string Name, string? Description, IReadOnlyList<string> Aliases, IReadOnlyList<string> Examples, IReadOnlyList<OntologyAttribute> Attributes);

/// <summary>A relation type of a domain, and the entity types it may join.</summary>
/// <param name="Name">Its name, such as <c>PARTY_TO</c>.</param>
/// <param name="Description">What it means, for the model.</param>
/// <param name="From">The entity types it may start at.</param>
/// <param name="To">The entity types it may end at.</param>
/// <param name="Symmetric">Whether it holds both ways.</param>
public sealed record OntologyRelationType(string Name, string? Description, IReadOnlyList<string> From, IReadOnlyList<string> To, bool Symmetric);

/// <summary>How a type given by a model was classified against the ontology.</summary>
public enum OntologyMatchKind
{
    /// <summary>It is a declared name.</summary>
    Exact = 0,

    /// <summary>It is an alias of a declared type, or a declared name in another case.</summary>
    Alias = 1,

    /// <summary>It is unknown and was kept under <c>Other</c>.</summary>
    Other = 2,

    /// <summary>It is unknown and is dropped.</summary>
    Dropped = 3,

    /// <summary>It is unknown and fails the extraction.</summary>
    Failed = 4,
}

/// <summary>The result of classifying a type.</summary>
/// <param name="Kind">How it was classified.</param>
/// <param name="Type">The declared type it maps to, <c>Other</c>, or null when it is dropped or fails.</param>
public sealed record OntologyMatch(OntologyMatchKind Kind, string? Type)
{
    /// <summary>Whether the item is kept.</summary>
    public bool IsKept => Kind is OntologyMatchKind.Exact or OntologyMatchKind.Alias or OntologyMatchKind.Other;
}

/// <summary>
/// A domain ontology (RAG-ONT-1 to RAG-ONT-6; design 04, section 11; L04, section 1.5): the entity types a graph may hold,
/// the relation types that may join them and their attributes. It classifies what a model extracts, narrows the schema
/// the model is given, and writes the type block of an extraction prompt. Built from a resolved template of the kind
/// <see cref="TemplateKind.Ontology"/>.
/// </summary>
public sealed class OntologyModel
{
    /// <summary>The type an unknown entity takes under <see cref="UnknownEntityRule.KeepAsOther"/>.</summary>
    public const string OtherType = "Other";

    private readonly Dictionary<string, string> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _byAlias = new(StringComparer.OrdinalIgnoreCase);

    private OntologyModel(IReadOnlyList<OntologyEntityType> entities, IReadOnlyList<OntologyRelationType> relations, UnknownEntityRule unknownEntity, UnknownRelationRule unknownRelation, IReadOnlyList<TemplateFinding> findings)
    {
        EntityTypes = entities;
        RelationTypes = relations;
        UnknownEntity = unknownEntity;
        UnknownRelation = unknownRelation;
        Findings = findings;
        foreach (var entity in entities)
        {
            _byName.TryAdd(entity.Name, entity.Name);
            foreach (var alias in entity.Aliases)
            {
                _byAlias.TryAdd(Normalise(alias), entity.Name);
            }
        }
    }

    /// <summary>The entity types, in the order declared.</summary>
    public IReadOnlyList<OntologyEntityType> EntityTypes { get; }

    /// <summary>The relation types, in the order declared.</summary>
    public IReadOnlyList<OntologyRelationType> RelationTypes { get; }

    /// <summary>What happens to an entity of an undeclared type.</summary>
    public UnknownEntityRule UnknownEntity { get; }

    /// <summary>What happens to a relation of an undeclared type.</summary>
    public UnknownRelationRule UnknownRelation { get; }

    /// <summary>The findings of the rules of the kind (TPL-641, TPL-642): empty for a valid ontology.</summary>
    public IReadOnlyList<TemplateFinding> Findings { get; }

    /// <summary>Reads an ontology from a resolved template document.</summary>
    /// <param name="document">The resolved document.</param>
    public static OntologyModel From(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var findings = new List<TemplateFinding>();
        var entities = new List<OntologyEntityType>();
        if (document["entityTypes"] is JsonArray entityArray)
        {
            for (var i = 0; i < entityArray.Count; i++)
            {
                if (entityArray[i] is not JsonObject e || Text(e, "name") is not { Length: > 0 } name)
                {
                    findings.Add(new("TPL-641", $"/entityTypes/{i}", "An entity type needs a name."));
                    continue;
                }

                var attributes = new List<OntologyAttribute>();
                if (e["attributes"] is JsonArray attributeArray)
                {
                    for (var j = 0; j < attributeArray.Count; j++)
                    {
                        if (attributeArray[j] is JsonObject a && Text(a, "name") is { Length: > 0 } attributeName)
                        {
                            attributes.Add(new(attributeName, Text(a, "type") ?? "string", Text(a, "description"), Text(a, "normalise")));
                        }
                    }
                }

                entities.Add(new(name, Text(e, "description"), Texts(e, "aliases"), Texts(e, "examples"), attributes));
            }
        }

        var relations = new List<OntologyRelationType>();
        if (document["relationTypes"] is JsonArray relationArray)
        {
            for (var i = 0; i < relationArray.Count; i++)
            {
                if (relationArray[i] is not JsonObject r || Text(r, "name") is not { Length: > 0 } name)
                {
                    findings.Add(new("TPL-641", $"/relationTypes/{i}", "A relation type needs a name."));
                    continue;
                }

                relations.Add(new(name, Text(r, "description"), Texts(r, "from"), Texts(r, "to"), r["symmetric"] is JsonValue s && s.TryGetValue<bool>(out var symmetric) && symmetric));
            }
        }

        var rules = document["rules"] as JsonObject;
        var unknownEntity = Text(rules, "unknownEntityType") switch
        {
            "keep-as-other" => UnknownEntityRule.KeepAsOther,
            "fail" => UnknownEntityRule.Fail,
            _ => UnknownEntityRule.MapOrDrop,
        };
        var unknownRelation = Text(rules, "unknownRelationType") switch
        {
            "keep" => UnknownRelationRule.Keep,
            "fail" => UnknownRelationRule.Fail,
            _ => UnknownRelationRule.Drop,
        };

        findings.AddRange(Check(entities, relations));
        return new OntologyModel(entities, relations, unknownEntity, unknownRelation, findings);
    }

    /// <summary>Classifies an entity type a model gave: by declared name, then by alias, ignoring case, spaces and separators.</summary>
    /// <param name="type">The type the model gave.</param>
    public OntologyMatch ClassifyEntity(string? type)
    {
        if (!string.IsNullOrWhiteSpace(type))
        {
            if (_byName.TryGetValue(type.Trim(), out var declared))
            {
                return new(string.Equals(declared, type.Trim(), StringComparison.Ordinal) ? OntologyMatchKind.Exact : OntologyMatchKind.Alias, declared);
            }

            var normalised = Normalise(type);
            if (_byAlias.TryGetValue(normalised, out var aliased))
            {
                return new(OntologyMatchKind.Alias, aliased);
            }

            if (_byName.Keys.FirstOrDefault(name => Normalise(name) == normalised) is { } loose)
            {
                return new(OntologyMatchKind.Alias, _byName[loose]);
            }
        }

        return UnknownEntity switch
        {
            UnknownEntityRule.KeepAsOther => new(OntologyMatchKind.Other, OtherType),
            UnknownEntityRule.Fail => new(OntologyMatchKind.Failed, null),
            _ => new(OntologyMatchKind.Dropped, null),
        };
    }

    /// <summary>
    /// Decides a relation between two classified entities: kept when its type is declared and allows the two types (or
    /// the reverse, for a symmetric one); otherwise by <see cref="UnknownRelation"/> for an undeclared type, and dropped for
    /// a declared type that does not allow these ends.
    /// </summary>
    /// <param name="relation">The relation type the model gave.</param>
    /// <param name="fromType">The classified type of its source entity.</param>
    /// <param name="toType">The classified type of its target entity.</param>
    public OntologyMatch ClassifyRelation(string? relation, string fromType, string toType)
    {
        var declared = RelationTypes.FirstOrDefault(r => string.Equals(r.Name, relation?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? RelationTypes.FirstOrDefault(r => relation is not null && Normalise(r.Name) == Normalise(relation));
        if (declared is null)
        {
            return UnknownRelation switch
            {
                UnknownRelationRule.Keep => new(OntologyMatchKind.Other, relation?.Trim()),
                UnknownRelationRule.Fail => new(OntologyMatchKind.Failed, null),
                _ => new(OntologyMatchKind.Dropped, null),
            };
        }

        var allowed = Joins(declared, fromType, toType) || (declared.Symmetric && Joins(declared, toType, fromType));
        return allowed
            ? new(string.Equals(declared.Name, relation, StringComparison.Ordinal) ? OntologyMatchKind.Exact : OntologyMatchKind.Alias, declared.Name)
            : new(OntologyMatchKind.Dropped, null);
    }

    /// <summary>The entity type of a name, if declared.</summary>
    /// <param name="name">The declared name.</param>
    public OntologyEntityType? Entity(string name) => EntityTypes.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The block of the extraction prompt that gives the model the ontology (design 04, section 11): the entity types with
    /// their descriptions, examples and attributes, then the relation types with the types they join. It comes before the
    /// skill's instructions, and is the same for the same ontology.
    /// </summary>
    public string PromptBlock()
    {
        var text = new StringBuilder();
        text.AppendLine("Use only these entity types:");
        foreach (var entity in EntityTypes)
        {
            text.Append("- ").Append(entity.Name);
            if (!string.IsNullOrWhiteSpace(entity.Description))
            {
                text.Append(": ").Append(entity.Description);
            }

            text.AppendLine();
            if (entity.Examples.Count > 0)
            {
                text.Append("  Examples: ").AppendLine(string.Join(", ", entity.Examples));
            }

            foreach (var attribute in entity.Attributes)
            {
                text.Append("  Attribute ").Append(attribute.Name).Append(" (").Append(attribute.Type).Append(')');
                if (!string.IsNullOrWhiteSpace(attribute.Description))
                {
                    text.Append(": ").Append(attribute.Description);
                }

                text.AppendLine();
            }
        }

        if (RelationTypes.Count > 0)
        {
            text.AppendLine("Use only these relation types, between the entity types given:");
            foreach (var relation in RelationTypes)
            {
                text.Append("- ").Append(relation.Name).Append(" (").Append(string.Join(" | ", relation.From)).Append(" -> ").Append(string.Join(" | ", relation.To)).Append(')');
                if (relation.Symmetric)
                {
                    text.Append(", both ways");
                }

                if (!string.IsNullOrWhiteSpace(relation.Description))
                {
                    text.Append(": ").Append(relation.Description);
                }

                text.AppendLine();
            }
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// The graph schema narrowed to the ontology: the entity type and the relation type become enumerations of the
    /// declared names, so that structured output keeps the model to them. The schema is the shape of the target
    /// <c>graph</c>: <c>entities[]</c> with <c>type</c>, <c>relations[]</c> with <c>type</c>. The argument is not changed.
    /// </summary>
    /// <param name="schema">The extraction's output schema.</param>
    public JsonObject NarrowGraphSchema(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var copy = (JsonObject)schema.DeepClone();
        var entityNames = EntityTypes.Select(e => e.Name).Concat(UnknownEntity == UnknownEntityRule.KeepAsOther ? [OtherType] : []).ToArray();
        SetEnum(copy, "entities", entityNames);
        if (RelationTypes.Count > 0 && UnknownRelation != UnknownRelationRule.Keep)
        {
            SetEnum(copy, "relations", [.. RelationTypes.Select(r => r.Name)]);
        }

        return copy;
    }

    private static void SetEnum(JsonObject schema, string list, string[] names)
    {
        if (schema["properties"]?[list]?["items"]?["properties"] is JsonObject itemProperties)
        {
            var type = itemProperties["type"] as JsonObject ?? new JsonObject { ["type"] = "string" };
            type["enum"] = new JsonArray([.. names.Select(name => (JsonNode)JsonValue.Create(name)!)]);
            itemProperties["type"] = type;
        }
    }

    private static bool Joins(OntologyRelationType relation, string fromType, string toType) =>
        (relation.From.Count == 0 || relation.From.Contains(fromType, StringComparer.Ordinal)) && (relation.To.Count == 0 || relation.To.Contains(toType, StringComparer.Ordinal));

    private static IEnumerable<TemplateFinding> Check(List<OntologyEntityType> entities, List<OntologyRelationType> relations)
    {
        // TPL-641: names unique, aliases included; every end of a relation names a declared entity type.
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entities.Count; i++)
        {
            foreach (var name in new[] { entities[i].Name }.Concat(entities[i].Aliases))
            {
                if (!seen.TryAdd(Normalise(name), entities[i].Name) && !string.Equals(seen[Normalise(name)], entities[i].Name, StringComparison.Ordinal))
                {
                    yield return new("TPL-641", $"/entityTypes/{i}", $"The name or alias '{name}' is also used by the entity type '{seen[Normalise(name)]}'.") { Fix = "Give each type and alias a name that no other type uses." };
                }
                else if (name == entities[i].Name && entities.Take(i).Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return new("TPL-641", $"/entityTypes/{i}/name", $"The entity type '{name}' is declared twice.");
                }
            }
        }

        var declared = entities.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < relations.Count; i++)
        {
            if (relations.Take(i).Any(r => string.Equals(r.Name, relations[i].Name, StringComparison.OrdinalIgnoreCase)))
            {
                yield return new("TPL-641", $"/relationTypes/{i}/name", $"The relation type '{relations[i].Name}' is declared twice.");
            }

            foreach (var (end, names) in new[] { ("from", relations[i].From), ("to", relations[i].To) })
            {
                for (var j = 0; j < names.Count; j++)
                {
                    if (!declared.Contains(names[j]))
                    {
                        yield return new("TPL-641", $"/relationTypes/{i}/{end}/{j}", $"The relation '{relations[i].Name}' names the entity type '{names[j]}', which the ontology does not declare.");
                    }
                }
            }
        }

        // TPL-642 (the part that needs no catalogue): an attribute's type is one the ontology knows.
        for (var i = 0; i < entities.Count; i++)
        {
            for (var j = 0; j < entities[i].Attributes.Count; j++)
            {
                if (entities[i].Attributes[j].Type is not ("string" or "number" or "integer" or "boolean" or "date"))
                {
                    yield return new("TPL-642", $"/entityTypes/{i}/attributes/{j}/type", $"'{entities[i].Attributes[j].Type}' is not an attribute type: string, number, integer, boolean or date.");
                }
            }
        }
    }

    private static string Normalise(string text) =>
        new([.. text.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit)]);

    private static string? Text(JsonObject? obj, string member) => obj?[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string[] Texts(JsonObject obj, string member) =>
        obj[member] is JsonArray array ? [.. array.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : null).OfType<string>()] : [];
}
