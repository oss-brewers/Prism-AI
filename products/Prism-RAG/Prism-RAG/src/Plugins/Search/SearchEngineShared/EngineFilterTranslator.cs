using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// The portable filter as the engine's query language, evaluated exactly by the engine. Equality and membership are
/// term tests; a range is a range test on the field's native type; a substring, a prefix and a suffix are wildcard and
/// prefix tests on a keyword; presence is an exists test. A text field is tested on its exact copy, a scope id in the
/// platform's spelling whichever way it was given, and a path into a JSON field on the record's JSON leaves: text and
/// truth values as keywords, numbers and instants as nested typed leaves. A field the collection does not have holds
/// no value.
/// </summary>
internal sealed class EngineFilterTranslator(EngineLayout layout, EngineLanguages languages) : IFilterVisitor<JsonNode>
{
    /// <summary>A query no record passes.</summary>
    public static JsonObject Nothing() => new() { ["match_none"] = new JsonObject() };

    /// <summary>A query every record passes.</summary>
    public static JsonObject Everything() => new() { ["match_all"] = new JsonObject() };

    /// <summary>The query of a filter.</summary>
    public JsonNode Translate(Filter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Accept(this);
    }

    public JsonNode VisitAnd(AndFilter filter) =>
        filter.Operands.Count == 0 ? Everything() : Bool("filter", [.. filter.Operands.Select(operand => operand.Accept(this))]);

    public JsonNode VisitOr(OrFilter filter)
    {
        if (filter.Operands.Count == 0)
        {
            return Nothing();
        }

        var any = Bool("should", [.. filter.Operands.Select(operand => operand.Accept(this))]);
        ((JsonObject)any["bool"]!)["minimum_should_match"] = 1;
        return any;
    }

    public JsonNode VisitNot(NotFilter filter) => Bool("must_not", [filter.Operand.Accept(this)]);

    public JsonNode VisitEquals(EqualsFilter filter) =>
        filter.Value.Kind == FilterValueKind.Null ? Bool("must_not", [Exists(filter.Field)]) : Equal(filter.Field, filter.Value);

    public JsonNode VisitIn(InFilter filter)
    {
        if (filter.Values.Count == 0)
        {
            return Nothing();
        }

        if (Kind(filter.Field) is FieldKind.Json or FieldKind.Missing)
        {
            return VisitOr(new OrFilter([.. filter.Values.Select(value => Filter.Eq(filter.Field, value))]));
        }

        var values = new JsonArray();
        foreach (var value in filter.Values.Where(value => value.Kind != FilterValueKind.Null))
        {
            values.Add(Term(filter.Field, value));
        }

        return values.Count == 0 ? Nothing() : new JsonObject { ["terms"] = new JsonObject { [filter.Field] = values } };
    }

    public JsonNode VisitRange(RangeFilter filter)
    {
        var bounds = new JsonObject();
        void Bound(FilterValue? value, string inclusive, string exclusive, bool include, Func<FilterValue, JsonNode?> render)
        {
            if (value is { Kind: not FilterValueKind.Null } bound)
            {
                bounds[include ? inclusive : exclusive] = render(bound);
            }
        }

        if (Kind(filter.Field) == FieldKind.Missing)
        {
            return Nothing();
        }

        if (Kind(filter.Field) == FieldKind.Json)
        {
            var sample = filter.From ?? filter.To;
            switch (sample?.Kind)
            {
                case FilterValueKind.Integer or FilterValueKind.Number or FilterValueKind.DateTime:
                    var key = sample.Value.Kind == FilterValueKind.DateTime ? "d" : "n";
                    Bound(filter.From, "gte", "gt", filter.IncludeFrom, value => Typed(value));
                    Bound(filter.To, "lte", "lt", filter.IncludeTo, value => Typed(value));
                    return Nested(filter.Field, new JsonObject { ["range"] = new JsonObject { [$"{EngineLayout.TypedLeaves}.{key}"] = bounds } });
                case FilterValueKind.String:
                    Bound(filter.From, "gte", "gt", filter.IncludeFrom, value => EngineCodec.Leaf(filter.Field, (string)value.Value!));
                    Bound(filter.To, "lte", "lt", filter.IncludeTo, value => EngineCodec.Leaf(filter.Field, (string)value.Value!));
                    return Bool("filter",
                    [
                        Prefix(EngineLayout.JsonLeaves, EngineCodec.Leaf(filter.Field, string.Empty)),
                        new JsonObject { ["range"] = new JsonObject { [EngineLayout.JsonLeaves] = bounds } },
                    ]);
                default:
                    return Exists(filter.Field);
            }
        }

        Bound(filter.From, "gte", "gt", filter.IncludeFrom, value => Term(filter.Field, value));
        Bound(filter.To, "lte", "lt", filter.IncludeTo, value => Term(filter.Field, value));
        return bounds.Count == 0 ? Exists(filter.Field) : new JsonObject { ["range"] = new JsonObject { [filter.Field] = bounds } };
    }

    public JsonNode VisitContains(ContainsFilter filter) => Pattern(filter.Field, $"*{Escape(filter.Text)}*");

    public JsonNode VisitStartsWith(StartsWithFilter filter) => Kind(filter.Field) switch
    {
        FieldKind.Missing => Nothing(),
        FieldKind.Json => Prefix(EngineLayout.JsonLeaves, EngineCodec.Leaf(filter.Field, filter.Text)),
        _ => Prefix(filter.Field, filter.Text),
    };

    public JsonNode VisitEndsWith(EndsWithFilter filter) => Pattern(filter.Field, $"*{Escape(filter.Text)}");

    public JsonNode VisitExists(ExistsFilter filter) => Exists(filter.Field);

    private JsonObject Equal(string field, FilterValue value)
    {
        switch (Kind(field))
        {
            case FieldKind.Missing:
                return Nothing();
            case FieldKind.Json when value.Kind is FilterValueKind.Integer or FilterValueKind.Number or FilterValueKind.DateTime:
                var key = value.Kind == FilterValueKind.DateTime ? "d" : "n";
                return Nested(field, new JsonObject { ["term"] = new JsonObject { [$"{EngineLayout.TypedLeaves}.{key}"] = Typed(value) } });
            case FieldKind.Json:
                return new JsonObject { ["term"] = new JsonObject { [EngineLayout.JsonLeaves] = EngineCodec.Leaf(field, EngineCodec.LeafText(value.Value)) } };
            default:
                return new JsonObject { ["term"] = new JsonObject { [field] = Term(field, value) } };
        }
    }

    private JsonObject Exists(string field)
    {
        switch (Kind(field))
        {
            case FieldKind.Missing:
                return Nothing();
            case FieldKind.Json:
                var any = Bool("should", [Prefix(EngineLayout.JsonLeaves, EngineCodec.Leaf(field, string.Empty)), Prefix(EngineLayout.JsonLeaves, field + ".")]);
                ((JsonObject)any["bool"]!)["minimum_should_match"] = 1;
                return any;
            case FieldKind.Text:
                // A text longer than its exact copy keeps is in its analysed copies only.
                var copies = Bool("should", [.. languages.Keys.Select(language => (JsonNode)ExistsOf(EngineLayout.TextCopy(field, language))), ExistsOf(field)]);
                ((JsonObject)copies["bool"]!)["minimum_should_match"] = 1;
                return copies;
            default:
                return ExistsOf(field);
        }
    }

    private JsonObject Pattern(string field, string pattern) => Kind(field) switch
    {
        FieldKind.Missing => Nothing(),
        FieldKind.Json => Wildcard(EngineLayout.JsonLeaves, Escape(field) + EngineLayout.PathSeparator + pattern),
        _ => Wildcard(field, pattern),
    };

    private FieldKind Kind(string field)
    {
        if (EngineLayout.ScopeFields.Contains(field))
        {
            return FieldKind.Plain;
        }

        if (layout.Find(field) is { } spec)
        {
            return spec.Type switch
            {
                FieldType.Text => FieldKind.Text,
                FieldType.Json => FieldKind.Json,
                FieldType.DenseVector or FieldType.SparseVector => FieldKind.Missing,
                _ => FieldKind.Plain,
            };
        }

        return layout.JsonFieldOf(field) is null ? FieldKind.Missing : FieldKind.Json;
    }

    // A value as the field's native type takes it: a scope id in the platform's spelling, an instant as UTC text.
    private static JsonNode? Term(string field, FilterValue value) => value.Value switch
    {
        string text when EngineCodec.IsScopeId(field) => EngineCodec.PlatformId(field, text),
        DateTimeOffset instant => EngineCodec.Instant(instant),
        _ => EngineCodec.Node(value.Value),
    };

    private static JsonNode? Typed(FilterValue value) => value.Value switch
    {
        DateTimeOffset instant => EngineCodec.Instant(instant),
        long integer => (double)integer,
        _ => EngineCodec.Node(value.Value),
    };

    private static JsonObject Nested(string path, JsonObject test) => new()
    {
        ["nested"] = new JsonObject
        {
            ["path"] = EngineLayout.TypedLeaves,
            ["query"] = Bool("filter", [new JsonObject { ["term"] = new JsonObject { [$"{EngineLayout.TypedLeaves}.p"] = path } }, test]),
        },
    };

    private static JsonObject Bool(string occurrence, JsonNode[] clauses)
    {
        var array = new JsonArray();
        foreach (var clause in clauses)
        {
            array.Add(clause);
        }

        return new JsonObject { ["bool"] = new JsonObject { [occurrence] = array } };
    }

    private static JsonObject ExistsOf(string field) => new() { ["exists"] = new JsonObject { ["field"] = field } };

    private static JsonObject Prefix(string field, string prefix) => new() { ["prefix"] = new JsonObject { [field] = new JsonObject { ["value"] = prefix } } };

    private static JsonObject Wildcard(string field, string pattern) => new() { ["wildcard"] = new JsonObject { [field] = new JsonObject { ["value"] = pattern } } };

    // The characters a wildcard pattern reads specially, taken literally.
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character is '*' or '?' or '\\')
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }

    private enum FieldKind
    {
        Plain,
        Text,
        Json,
        Missing,
    }
}

/// <summary>The parts of a search body every leg shares: the scope, the order of a scan, and what a refused field means.</summary>
internal static class EngineQueries
{
    /// <summary>
    /// The records of a scope that pass a filter: the workspace, the datasets, unless asked otherwise only the records
    /// that are switched on, and the filter's own query.
    /// </summary>
    public static JsonObject Scope(IndexScope scope, bool includeUnavailable, Filter? filter, EngineLayout layout, EngineLanguages languages)
    {
        var datasets = new JsonArray();
        foreach (var dataset in scope.Datasets)
        {
            datasets.Add(dataset.ToString());
        }

        var conditions = new JsonArray
        {
            new JsonObject { ["term"] = new JsonObject { [IndexFields.WorkspaceId] = scope.Workspace.ToString() } },
            new JsonObject { ["terms"] = new JsonObject { [IndexFields.DatasetId] = datasets } },
        };
        if (filter is not null)
        {
            conditions.Add(new EngineFilterTranslator(layout, languages).Translate(filter));
        }

        var test = new JsonObject { ["filter"] = conditions };
        if (!includeUnavailable)
        {
            test["must_not"] = new JsonArray { new JsonObject { ["term"] = new JsonObject { [IndexFields.Available] = false } } };
        }

        return new JsonObject { ["bool"] = test };
    }

    /// <summary>The sort of a scan: each field in turn, a missing value after the others ascending and before them descending, then the id.</summary>
    /// <exception cref="PermanentPortException">A field is a JSON path or a vector, which cannot be ordered by.</exception>
    public static JsonArray Sort(IReadOnlyList<SortField> order, EngineLayout layout)
    {
        var sort = new JsonArray();
        foreach (var field in order)
        {
            var spec = layout.Find(field.Field);
            if (spec?.Type is FieldType.Json or FieldType.DenseVector or FieldType.SparseVector || (spec is null && !EngineLayout.ScopeFields.Contains(field.Field) && layout.JsonFieldOf(field.Field) is not null))
            {
                throw new PermanentPortException($"A scan cannot be ordered by '{field.Field}': order by a keyword, number, truth value, instant or text field.");
            }

            sort.Add(new JsonObject
            {
                [field.Field] = new JsonObject
                {
                    ["order"] = field.Descending ? "desc" : "asc",
                    ["missing"] = field.Descending ? "_first" : "_last",
                    ["unmapped_type"] = "keyword",
                },
            });
        }

        sort.Add(new JsonObject { [IndexFields.Id] = new JsonObject { ["order"] = "asc" } });
        return sort;
    }

    /// <summary>The fields a read leaves out of a document's source: the plugin's own, and the vector unless it is asked for.</summary>
    public static JsonObject Source(EngineLayout layout, bool withVector)
    {
        var excludes = new JsonArray { EngineLayout.InternalPrefix + "*" };
        if (!withVector && layout.Vector is { } vector)
        {
            excludes.Add(vector.Name);
        }

        return new JsonObject { ["excludes"] = excludes };
    }

    /// <summary>The query-string form of <see cref="Source"/>, for a read by id.</summary>
    public static string SourceExcludes(EngineLayout layout, bool withVector) =>
        string.Join(',', ((JsonArray)Source(layout, withVector)["excludes"]!).Select(item => Uri.EscapeDataString(item!.GetValue<string>())));

    /// <summary>A number as the engine reads it in a URL.</summary>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
