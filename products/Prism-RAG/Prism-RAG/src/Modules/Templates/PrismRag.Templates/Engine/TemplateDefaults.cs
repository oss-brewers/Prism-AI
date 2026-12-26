using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Engine;

/// <summary>
/// The defaults of each kind (L04, section 2): not written into a template or its identity, but applied by the consumer of
/// a resolved template. Their <see cref="Version"/> is part of a consumer's stage key, so that a changed default re-runs
/// what it affects.
/// </summary>
internal static class TemplateDefaults
{
    /// <summary>The version of the defaults below. Raised whenever one changes.</summary>
    public const int Version = 1;

    /// <summary>The document with the kind's defaults filled in where the template is silent. The argument is not changed.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="resolved">The resolved template.</param>
    public static JsonObject Apply(TemplateKind kind, JsonObject resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return TemplateMerge.Merge(For(kind), resolved);
    }

    /// <summary>The defaults of a kind.</summary>
    /// <param name="kind">The kind.</param>
    public static JsonObject For(TemplateKind kind) => kind switch
    {
        TemplateKind.Ingestion => new JsonObject
        {
            ["stages"] = new JsonObject
            {
                ["parse"] = new JsonObject { ["parser"] = "auto", ["isolation"] = "auto" },
                ["chunk"] = new JsonObject { ["chunker"] = "token" },
                ["embed"] = new JsonObject { ["fields"] = new JsonArray("indexText"), ["filenameWeight"] = 0.1 },
                ["index"] = new JsonObject { ["batchSize"] = 64 },
            },
        },
        TemplateKind.Extraction => new JsonObject
        {
            ["scope"] = "chunk",
            ["input"] = new JsonObject { ["select"] = "all", ["maxTokens"] = 6000 },
            ["onInvalid"] = "repair-once",
            ["limits"] = new JsonObject { ["rounds"] = 0, ["maxOutputTokens"] = 2000, ["timeoutSeconds"] = 60 },
            ["required"] = false,
        },
        TemplateKind.Compilation => new JsonObject { ["quietPeriodSeconds"] = 300 },
        TemplateKind.Retrieval => new JsonObject
        {
            ["strategy"] = "hybrid",
            ["answer"] = new JsonObject
            {
                ["citations"] = new JsonObject { ["markers"] = true, ["attribute"] = false, ["check"] = false, ["inline"] = false },
                ["historyTurns"] = 4,
            },
            ["limits"] = new JsonObject { ["timeoutSeconds"] = 30 },
        },
        TemplateKind.Ontology => new JsonObject
        {
            ["rules"] = new JsonObject { ["unknownEntityType"] = "map-or-drop", ["unknownRelationType"] = "drop" },
        },
        TemplateKind.Profile => new JsonObject { ["architecture"] = "custom" },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a template kind."),
    };
}
