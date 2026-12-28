using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>What a context layer is drawn from: templates that exist in Prism-RAG, in their resolved form, and the datasets, pins, memories and
/// sources that use them (T10.3).</summary>
public sealed record ContextImport
{
    /// <summary>The slug of the design the canvas is for: a template named <c>&lt;design&gt;-&lt;id&gt;</c> becomes the node <c>id</c>.</summary>
    public required string Design { get; init; }

    /// <summary>The context binding.</summary>
    public string? Binding { get; init; }

    /// <summary>The templates: ingestion, extraction, compilation and retrieval. A template that extends another of the list is drawn resolved;
    /// one that extends a template not in the list cannot be drawn.</summary>
    public IReadOnlyList<TemplateDocument> Templates { get; init; } = [];

    /// <summary>The datasets, with their embedding models.</summary>
    public IReadOnlyList<DatasetRequest> Datasets { get; init; } = [];

    /// <summary>Which ingestion templates each dataset pins, in order, by name or reference.</summary>
    public IReadOnlyList<DatasetPin> Pins { get; init; } = [];

    /// <summary>The memories.</summary>
    public IReadOnlyList<MemoryRequest> Memories { get; init; } = [];

    /// <summary>The sources of the datasets.</summary>
    public IReadOnlyList<SourceRequest> Sources { get; init; } = [];
}

/// <summary>Draws a context layer from templates that exist in Prism-RAG (T10.3; L04, section 6; design 03, section 7): the context compiler's
/// mapping run backwards. A template's parts that a node has a field for become that field (a plugin and its settings, a rule from <c>match</c>,
/// the fields of a schema, functions as attached nodes); what remains of it is kept on its node under <c>config.extra</c>, so that the canvas
/// compiles back to the same template, member for member, and therefore to the same identity. A template it cannot draw is an
/// <see cref="ArgumentException"/>: one of a kind a layer does not have, or one that extends a template not given.</summary>
public static class ContextCanvasImporter
{
    private const string Bound = "main";

    /// <summary>The canvas of a context layer.</summary>
    public static CanvasDocument Import(ContextImport input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new Drawing(input).Draw();
    }

    /// <summary>A template with the template it extends merged under it, as Prism-RAG resolves it; one that extends none, as it is.</summary>
    public static JsonObject Resolve(TemplateDocument template, IReadOnlyList<TemplateDocument> others)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(others);
        return Resolve(template, others, new HashSet<string>(StringComparer.Ordinal));
    }

    private static JsonObject Resolve(TemplateDocument template, IReadOnlyList<TemplateDocument> others, HashSet<string> seen)
    {
        var body = JsonNode.Parse(template.Body.GetRawText()) as JsonObject ?? throw new ArgumentException($"The template '{template.Name}' is not an object.", nameof(template));
        if (body["extends"] is not JsonValue extends || !extends.TryGetValue<string>(out var reference))
        {
            return body;
        }

        var parentName = BaseName(reference);
        var parent = others.FirstOrDefault(t => t.Kind == template.Kind && BaseName(t.Name) == parentName);
        if (parent is null || !seen.Add(template.Kind + "/" + parentName))
        {
            throw new ArgumentException($"The template '{template.Name}' extends '{reference}', which is not given in its resolved form.", nameof(template));
        }

        var resolved = Resolve(parent, others, seen);
        body.Remove("extends");
        TemplateForm.Merge(resolved, body);
        return resolved;
    }

    /// <summary>A template reference without its version: <c>name@3</c> and <c>name@sha256:…</c> are <c>name</c>.</summary>
    public static string BaseName(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var at = reference.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? reference : reference[..at];
    }

    private sealed class Drawing(ContextImport input)
    {
        private readonly List<CanvasNode> _nodes = [];
        private readonly List<CanvasEdge> _edges = [];
        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (TemplateDocument Template, JsonObject Body)> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _drawn = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _useIds = new(StringComparer.Ordinal);

        public CanvasDocument Draw()
        {
            foreach (var template in input.Templates)
            {
                if (!TemplateForm.Kinds.Contains(template.Kind))
                {
                    throw new ArgumentException($"A context layer has no template of the kind '{template.Kind}'.", nameof(input));
                }

                _byName[template.Kind + "/" + BaseName(template.Name)] = (template, Resolve(template, input.Templates));
            }

            // Which extraction and compilation templates one route alone names first: those are drawn on its route; the others stand alone.
            var named = input.Templates.Where(t => t.Kind == "ingestion").SelectMany(t =>
            {
                var stages = _byName["ingestion/" + BaseName(t.Name)].Body["stages"] as JsonObject;
                var first = (stages?["extract"] as JsonArray)?.FirstOrDefault() is JsonValue e && e.TryGetValue<string>(out var x) ? "extraction/" + BaseName(x) : null;
                var compile = stages?["compile"] is JsonValue c && c.TryGetValue<string>(out var y) ? "compilation/" + BaseName(y) : null;
                return new[] { first, compile }.OfType<string>();
            }).ToList();
            var references = input.Templates.Where(t => t.Kind == "ingestion").SelectMany(t => Referenced(_byName["ingestion/" + BaseName(t.Name)].Body)).ToList();
            var onRoute = named.Where(n => references.Count(r => r == n) == 1 && _byName.ContainsKey(n)).ToHashSet(StringComparer.Ordinal);

            foreach (var template in Ordered("extraction").Where(t => !onRoute.Contains("extraction/" + BaseName(t.Name))))
            {
                _drawn["extraction/" + BaseName(template.Name)] = Extraction(template, Id(template.Name, "extract")).Id;
            }

            foreach (var template in Ordered("compilation").Where(t => !onRoute.Contains("compilation/" + BaseName(t.Name))))
            {
                _drawn["compilation/" + BaseName(template.Name)] = Compilation(template, Id(template.Name, "compile")).Id;
            }

            // Routes: their ids sort in the order every dataset tries them, so that the compiler pins them so.
            var ingestion = Ordered("ingestion").ToList();
            var routeIds = RouteIds(ingestion);
            foreach (var template in ingestion)
            {
                Route(template, routeIds[template.Name], onRoute);
            }

            foreach (var template in Ordered("retrieval"))
            {
                Strategy(template);
            }

            Datasets();
            foreach (var memory in input.Memories.OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                Memory(memory);
            }

            var settings = new JsonObject { ["binding"] = input.Binding ?? Bound };
            return new CanvasDocument
            {
                Kind = CanvasKind.Context,
                Settings = Element(settings),
                Nodes = [.. _nodes],
                Edges = [.. _edges],
            };
        }

        private IEnumerable<TemplateDocument> Ordered(string kind) =>
            input.Templates.Where(t => t.Kind == kind).DistinctBy(t => BaseName(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal);

        private static IEnumerable<string> Referenced(JsonObject ingestion)
        {
            var stages = ingestion["stages"] as JsonObject;
            foreach (var item in (stages?["extract"] as JsonArray ?? []).OfType<JsonValue>())
            {
                if (item.TryGetValue<string>(out var reference))
                {
                    yield return "extraction/" + BaseName(reference);
                }
            }

            if (stages?["compile"] is JsonValue compile && compile.TryGetValue<string>(out var c))
            {
                yield return "compilation/" + BaseName(c);
            }
        }

        // ---- ids ----

        private string Id(string name, string fallback)
        {
            var prefix = input.Design + "-";
            var tail = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
            return Unique(Slug(tail, fallback));
        }

        private static string Slug(string text, string fallback)
        {
            var slug = new StringBuilder();
            foreach (var c in text.ToLowerInvariant())
            {
                var keep = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : '-';
                if (keep != '-' || (slug.Length > 0 && slug[^1] != '-'))
                {
                    slug.Append(keep);
                }
            }

            var id = slug.ToString().Trim('-');
            id = id.Length > 40 ? id[..40].TrimEnd('-') : id;
            return id.Length == 0 ? fallback : char.IsAsciiLetter(id[0]) && id is not ("sys" or "conv" or "env" or "loop" or "item") ? id : $"{fallback}-{id}";
        }

        private string Unique(string id)
        {
            var candidate = id;
            for (var n = 2; !_ids.Add(candidate); n++)
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{id}-{n}");
            }

            return candidate;
        }

        private Dictionary<string, string> RouteIds(List<TemplateDocument> ingestion)
        {
            var taken = new HashSet<string>(_ids, StringComparer.Ordinal);
            var derived = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var template in ingestion)
            {
                var prefix = input.Design + "-";
                var tail = template.Name.StartsWith(prefix, StringComparison.Ordinal) ? template.Name[prefix.Length..] : template.Name;
                var id = Slug(tail, "route");
                for (var n = 2; !taken.Add(id); n++)
                {
                    id = string.Create(CultureInfo.InvariantCulture, $"{Slug(tail, "route")}-{n}");
                }

                derived[template.Name] = id;
            }

            // A dataset tries its routes in the order of their ids, as the compiler does and CNV-232 judges: when the ids do not sort as the pins have
            // them, the routes (those of templates the layer does not draw too) are numbered in the pins' order.
            string? Drawn(string reference) => ingestion.FirstOrDefault(i => BaseName(i.Name) == BaseName(reference))?.Name;
            string IdOf(string reference) => Drawn(reference) is { } name ? derived[name] : Slug("use-" + reference, "route");
            var inOrder = input.Pins.All(pin =>
            {
                var ids = pin.Templates.Select(IdOf).ToList();
                return ids.SequenceEqual(ids.Order(StringComparer.Ordinal));
            });
            var ordered = derived;
            if (!inOrder)
            {
                var number = 0;
                string Numbered(string id) => string.Create(CultureInfo.InvariantCulture, $"r{++number:000}-{id}");
                ordered = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var reference in input.Pins.SelectMany(p => p.Templates).Distinct(StringComparer.Ordinal))
                {
                    if (Drawn(reference) is { } name)
                    {
                        ordered.TryAdd(name, Numbered(derived[name]));
                    }
                    else
                    {
                        _useIds.TryAdd(reference, Numbered(IdOf(reference)));
                    }
                }

                foreach (var template in ingestion.Where(t => !ordered.ContainsKey(t.Name)))
                {
                    ordered[template.Name] = Numbered(derived[template.Name]);
                }
            }

            foreach (var id in ordered.Values)
            {
                _ids.Add(id);
            }

            return ordered;
        }

        // ---- nodes ----

        private CanvasNode Add(string id, string type, JsonObject config)
        {
            var node = new CanvasNode(id, type) { Config = Element(config) };
            _nodes.Add(node);
            _ids.Add(id);
            return node;
        }

        private void Edge(string from, string to) => _edges.Add(new CanvasEdge(from, to));

        /// <summary>Names a node's template when its default name is not the template's.</summary>
        private void Name(JsonObject config, string id, string name)
        {
            if (TemplateForm.Name(input.Design, id) != name)
            {
                config["name"] = name;
            }
        }

        /// <summary>Puts on the node what of its template the node's fields did not give, compiling the node to see what they give.</summary>
        private CanvasNode Finish(string id, string type, JsonObject config, JsonObject template, Func<ContextCompiler.Builder, CanvasNode, TemplateDocument> compile)
        {
            var node = Add(id, type, config);
            var built = compile(new ContextCompiler.Builder(Snapshot(), input.Design, references: null), node);
            var rest = TemplateForm.Difference(template, (JsonObject)JsonNode.Parse(built.Body.GetRawText())!);
            if (rest.Count == 0)
            {
                return node;
            }

            config["extra"] = rest;
            var finished = node with { Config = Element(config) };
            _nodes[_nodes.IndexOf(node)] = finished;
            return finished;
        }

        private CanvasDocument Snapshot() => new() { Kind = CanvasKind.Context, Nodes = [.. _nodes], Edges = [.. _edges] };

        private CanvasNode Extraction(TemplateDocument template, string id)
        {
            var body = _byName["extraction/" + BaseName(template.Name)].Body;
            var config = new JsonObject();
            Name(config, id, template.Name);
            Copy(body, config, "scope", "instructions", "skill", "onInvalid");
            var output = body["output"] as JsonObject;
            if (output?["target"] is JsonValue target && target.TryGetValue<string>(out var into))
            {
                if (into.StartsWith("artifact:", StringComparison.Ordinal))
                {
                    config["target"] = "artifact";
                    config["artifactKind"] = into["artifact:".Length..];
                }
                else
                {
                    config["target"] = into;
                }
            }

            if (output?["schema"] is JsonObject schema)
            {
                if (FieldSchema.FromJsonSchema(Element(schema)) is { } fields)
                {
                    config["fields"] = JsonNode.Parse(fields.GetRawText());
                }
                else
                {
                    config["schema"] = schema.DeepClone();
                }
            }

            Model(body["model"], config, "model");

            // The functions, numbered in the order the template lists them: map by field, then tools, then validate.
            var functions = new List<JsonObject>();
            if (body["map"] is JsonObject map)
            {
                foreach (var (field, value) in map)
                {
                    foreach (var reference in value is JsonArray list ? list.OfType<JsonValue>() : value is JsonValue one ? [one] : [])
                    {
                        if (reference.TryGetValue<string>(out var r))
                        {
                            functions.Add(new JsonObject { ["function"] = r, ["use"] = "map", ["field"] = field });
                        }
                    }
                }
            }

            foreach (var use in new[] { "tools", "validate" })
            {
                foreach (var reference in (body[use] as JsonArray ?? []).OfType<JsonValue>())
                {
                    if (reference.TryGetValue<string>(out var r))
                    {
                        functions.Add(new JsonObject { ["function"] = r, ["use"] = use });
                    }
                }
            }

            Attach(id, functions);
            return Finish(id, "extract", config, body, (b, n) => b.Extraction(n).Item1);
        }

        private void Attach(string to, List<JsonObject> functions)
        {
            for (var i = 0; i < functions.Count; i++)
            {
                var id = Unique(string.Create(CultureInfo.InvariantCulture, $"{to}-f{i + 1:000}"));
                Add(id, "function", functions[i]);
                Edge(id, to);
            }
        }

        private CanvasNode Compilation(TemplateDocument template, string id)
        {
            var body = _byName["compilation/" + BaseName(template.Name)].Body;
            var config = new JsonObject();
            Name(config, id, template.Name);
            if (body["compilers"] is JsonArray compilers)
            {
                var items = compilers.ToList();
                if (items.FirstOrDefault() is JsonObject first && first["compiler"] is JsonValue chosen && chosen.TryGetValue<string>(out var compiler))
                {
                    config["compiler"] = compiler;
                    if (first["scope"] is JsonValue scope && scope.TryGetValue<string>(out var s))
                    {
                        config["scope"] = s;
                    }

                    var settings = Settings(first, "compiler", "scope");
                    if (settings.Count > 0 && compiler is not ("compiler" or "scope" or "compilers" or "model" or "quietPeriodSeconds" or "name" or "extra"))
                    {
                        config[compiler] = settings;
                    }

                    items = items.Skip(1).ToList();
                }

                if (items.Count > 0)
                {
                    config["compilers"] = new JsonArray([.. items.Select(i => i?.DeepClone())]);
                }
            }

            Model(body["model"], config, "model");
            Copy(body, config, "quietPeriodSeconds");
            return Finish(id, "compile", config, body, (b, n) => b.Compilation(n).Item1);
        }

        private void Route(TemplateDocument template, string id, HashSet<string> onRoute)
        {
            var body = _byName["ingestion/" + BaseName(template.Name)].Body;
            var config = new JsonObject();
            Name(config, id, template.Name);
            if (body["match"] is JsonObject match && Rule(match) is { } rule)
            {
                config["match"] = rule;
            }

            // The route first, so that the stages after it are drawn from it; its leftovers once the chain is there.
            var route = Add(id, "route", config);
            var stages = body["stages"] as JsonObject ?? [];
            var at = id;
            foreach (var stage in ContextCompiler.Stages)
            {
                if (stages[stage] is not { } value)
                {
                    continue;
                }

                var node = stage switch
                {
                    "parse" or "chunk" when value is JsonObject s => Plugin(Unique(id + "-" + stage), stage, stage == "parse" ? "parser" : "chunker", s),
                    "enrich" when value is JsonArray list => Enrich(Unique(id + "-enrich"), list),
                    "extract" when value is JsonArray list => Extract(Unique(id + "-extract"), list, onRoute),
                    "compile" when value is JsonValue v && v.TryGetValue<string>(out var reference) => Compile(Unique(id + "-compile"), reference, onRoute),
                    "embed" or "index" when value is JsonObject s => Whole(Unique(id + "-" + stage), stage, s),
                    _ => null,
                };
                if (node is not null)
                {
                    Edge(at, node.Id);
                    at = node.Id;
                }
            }

            var built = new ContextCompiler.Builder(Snapshot(), input.Design, references: null).Ingestion(route).Item1;
            var rest = TemplateForm.Difference(body, (JsonObject)JsonNode.Parse(built.Body.GetRawText())!);
            if (rest.Count > 0)
            {
                config["extra"] = rest;
                _nodes[_nodes.IndexOf(route)] = route with { Config = Element(config) };
            }
        }

        private CanvasNode Plugin(string id, string type, string chooser, JsonObject stage)
        {
            var config = new JsonObject();
            var functions = new List<JsonObject>();
            if (stage["apply"] is JsonArray apply && apply.All(a => a is JsonValue v && v.TryGetValue<string>(out _)))
            {
                functions.AddRange(apply.Select(a => new JsonObject { ["function"] = a!.GetValue<string>(), ["use"] = "apply" }));
            }

            if (stage[chooser] is JsonValue chosen && chosen.TryGetValue<string>(out var plugin))
            {
                config[chooser] = plugin;
                var settings = Settings(stage, chooser, "apply");
                if (settings.Count > 0 && plugin != chooser)
                {
                    config[plugin] = settings;
                }
            }

            var node = Add(id, type, config);
            Attach(id, functions);
            return node;
        }

        private CanvasNode Enrich(string id, JsonArray list)
        {
            var config = new JsonObject();
            var items = list.ToList();
            if (items.FirstOrDefault() is JsonObject first && first["enricher"] is JsonValue chosen && chosen.TryGetValue<string>(out var enricher) && first["apply"] is null)
            {
                config["enricher"] = enricher;
                var settings = Settings(first, "enricher");
                if (settings.Count > 0 && enricher is not ("enricher" or "enrichers"))
                {
                    config[enricher] = settings;
                }

                items = items.Skip(1).ToList();
            }

            if (items.Count > 0)
            {
                config["enrichers"] = new JsonArray([.. items.Select(i => i?.DeepClone())]);
            }

            return Add(id, "enrich", config);
        }

        private CanvasNode Extract(string id, JsonArray list, HashSet<string> onRoute)
        {
            var references = list.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            var first = references.FirstOrDefault();
            CanvasNode node;
            if (first is not null && onRoute.Contains("extraction/" + BaseName(first)) && !_drawn.ContainsKey("extraction/" + BaseName(first)))
            {
                var template = _byName["extraction/" + BaseName(first)].Template;
                _drawn["extraction/" + BaseName(first)] = id;
                node = Extraction(template, id);
            }
            else
            {
                node = Add(id, "extract", first is null ? [] : new JsonObject { ["template"] = Reference(first, "extraction") });
            }

            if (references.Count > 1)
            {
                var config = (JsonObject)JsonNode.Parse(node.Config.GetRawText())!;
                config["also"] = new JsonArray([.. references.Skip(1).Select(r => (JsonNode)Reference(r, "extraction"))]);
                var changed = node with { Config = Element(config) };
                _nodes[_nodes.IndexOf(node)] = changed;
                node = changed;
            }

            return node;
        }

        private CanvasNode Compile(string id, string reference, HashSet<string> onRoute)
        {
            if (onRoute.Contains("compilation/" + BaseName(reference)) && !_drawn.ContainsKey("compilation/" + BaseName(reference)))
            {
                _drawn["compilation/" + BaseName(reference)] = id;
                return Compilation(_byName["compilation/" + BaseName(reference)].Template, id);
            }

            return Add(id, "compile", new JsonObject { ["template"] = Reference(reference, "compilation") });
        }

        /// <summary>A reference to a template: the name the canvas gives a template it draws, which the reference names without a version; the
        /// reference itself otherwise.</summary>
        private string Reference(string reference, string kind) =>
            _byName.TryGetValue(kind + "/" + BaseName(reference), out var drawn) && reference == BaseName(reference) ? drawn.Template.Name : reference;

        private CanvasNode Whole(string id, string type, JsonObject stage)
        {
            var functions = new List<JsonObject>();
            var config = (JsonObject)stage.DeepClone();
            if (config["apply"] is JsonArray apply && apply.All(a => a is JsonValue v && v.TryGetValue<string>(out _)))
            {
                functions.AddRange(apply.Select(a => new JsonObject { ["function"] = a!.GetValue<string>(), ["use"] = "apply" }));
                config.Remove("apply");
            }

            var node = Add(id, type, config);
            Attach(id, functions);
            return node;
        }

        private void Strategy(TemplateDocument template)
        {
            var body = _byName["retrieval/" + BaseName(template.Name)].Body;
            var id = Id(template.Name, "strategy");
            var config = new JsonObject();
            Name(config, id, template.Name);
            if (body["strategy"] is JsonValue s && s.TryGetValue<string>(out var strategy))
            {
                config["strategy"] = strategy;
                if (body[strategy] is JsonObject section && !ContextCompiler.StrategyFields.Contains(strategy))
                {
                    config[strategy] = section.DeepClone();
                }
            }

            Copy(body, config, "datasets");
            if (body["settings"] is JsonObject settings)
            {
                var rest = (JsonObject)settings.DeepClone();
                if (rest["topN"] is JsonValue top && top.TryGetValue<int>(out var topN) && topN is >= 1 and <= 100)
                {
                    config["topK"] = topN;
                    rest.Remove("topN");
                }

                if (rest.Count > 0)
                {
                    config["settings"] = rest;
                }
            }

            if (body["answer"] is JsonObject answer)
            {
                var answering = new JsonObject();
                Model(answer["model"], answering, "model");
                Copy(answer, answering, "instructions");
                if (answer["citations"] is JsonObject citations)
                {
                    var form = Canonical.Text(citations);
                    var choice = ContextCompiler.Citations.FirstOrDefault(c => Canonical.Text(JsonNode.Parse(c.Value)) == form).Key;
                    if (choice is not null)
                    {
                        answering["citations"] = choice;
                    }
                    else
                    {
                        answering["citationRules"] = citations.DeepClone();
                    }
                }

                var answerId = Unique(id + "-answer");
                Add(answerId, "answer-settings", answering);
                Edge(id, answerId);
            }

            _ids.Add(id);
            Finish(id, "strategy", config, body, (b, n) => b.Retrieval(n).Item1);
        }

        private void Datasets()
        {
            var datasets = input.Datasets.Select(d => d.Name).Concat(input.Pins.Select(p => p.Dataset)).Concat(input.Sources.Select(s => s.Dataset))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in datasets)
            {
                var config = new JsonObject { ["dataset"] = name };
                if (input.Datasets.FirstOrDefault(d => d.Name == name)?.EmbeddingModel is { } embedding)
                {
                    Model(JsonValue.Create(embedding), config, "embedding", "embedding");
                }

                var id = Unique(Slug("ds-" + name, "ds"));
                ids[name] = id;
                Add(id, "dataset", config);
                foreach (var reference in input.Pins.Where(p => p.Dataset == name).SelectMany(p => p.Templates))
                {
                    if (input.Templates.FirstOrDefault(t => t.Kind == "ingestion" && BaseName(t.Name) == BaseName(reference)) is { } template
                        && _nodes.FirstOrDefault(n => n.Type == "route" && new ContextCompiler.Builder(Snapshot(), input.Design, null).TemplateName(n) == template.Name) is { } route)
                    {
                        Edge(id, route.Id);
                    }
                    else
                    {
                        // A template the layer does not draw: a route that uses it as it is.
                        var routeId = Unique(_useIds.GetValueOrDefault(reference) ?? Slug("use-" + reference, "route"));
                        Add(routeId, "route", new JsonObject { ["template"] = reference });
                        Edge(id, routeId);
                    }
                }
            }

            foreach (var (source, i) in input.Sources.OrderBy(s => s.Dataset, StringComparer.Ordinal).ThenBy(s => s.Connector, StringComparer.Ordinal).Select((s, i) => (s, i)))
            {
                var config = new JsonObject();
                if (source.Connector == "urls")
                {
                    config["type"] = "urls";
                    if (source.Settings.ValueKind == JsonValueKind.Object && source.Settings.TryGetProperty("urls", out var urls))
                    {
                        config["urls"] = JsonNode.Parse(urls.GetRawText());
                    }
                }
                else
                {
                    config["type"] = "connector";
                    config["connector"] = source.Connector;
                    if (source.Settings.ValueKind == JsonValueKind.Object && source.Settings.EnumerateObject().Any() && source.Connector is not ("type" or "connector" or "schedule" or "urls"))
                    {
                        config[source.Connector] = JsonNode.Parse(source.Settings.GetRawText());
                    }
                }

                if (source.Schedule is { } schedule)
                {
                    config["schedule"] = schedule;
                }

                var id = Unique(string.Create(CultureInfo.InvariantCulture, $"source-{i + 1:00}"));
                Add(id, "source", config);
                Edge(id, ids[source.Dataset]);
            }
        }

        private void Memory(MemoryRequest memory)
        {
            var id = Unique(Slug(memory.Name.StartsWith(input.Design + "-", StringComparison.Ordinal) ? memory.Name[(input.Design.Length + 1)..] : memory.Name, "memory"));
            var config = memory.Settings.ValueKind == JsonValueKind.Object ? (JsonObject)JsonNode.Parse(memory.Settings.GetRawText())! : [];
            Name(config, id, memory.Name);
            if (memory.Extraction is { } extraction)
            {
                config["extraction"] = extraction;
            }

            Add(id, "memory", config);
        }

        // ---- parts ----

        /// <summary>A template's <c>match</c> as a route's rule; null when it is empty.</summary>
        internal static JsonObject? Rule(JsonObject match)
        {
            var all = new JsonArray();
            if (match["mediaTypes"] is JsonArray types && types.All(t => t is JsonValue v && v.TryGetValue<string>(out _)) && types.Count > 0)
            {
                all.Add(types.Count == 1
                    ? new JsonObject { ["left"] = ContextCompiler.MediaType, ["operator"] = "equals", ["right"] = types[0]!.DeepClone() }
                    : new JsonObject { ["left"] = ContextCompiler.MediaType, ["operator"] = "in", ["right"] = types.DeepClone() });
            }

            if (match["path"] is JsonValue path && path.TryGetValue<string>(out var glob))
            {
                all.Add(new JsonObject { ["left"] = ContextCompiler.Path, ["operator"] = "matches", ["right"] = TemplateForm.GlobPattern(glob), ["ignoreCase"] = true });
            }

            if (match["metadata"] is JsonObject metadata)
            {
                foreach (var condition in Conditions(metadata["all"]))
                {
                    all.Add(condition);
                }

                if (Conditions(metadata["any"]).ToList() is { Count: > 0 } any)
                {
                    all.Add(new JsonObject { ["any"] = new JsonArray([.. any]) });
                }
            }

            return all.Count == 0 ? null : new JsonObject { ["all"] = all };
        }

        private static IEnumerable<JsonNode> Conditions(JsonNode? list)
        {
            foreach (var item in (list as JsonArray ?? []).OfType<JsonObject>())
            {
                if (item["key"] is JsonValue k && k.TryGetValue<string>(out var key) && item["operator"] is JsonValue o && o.TryGetValue<string>(out var op)
                    && ContextCompiler.Operators.FirstOrDefault(p => p.Value == op).Key is { } rule && key.Length > 0 && !key.Contains('}', StringComparison.Ordinal))
                {
                    var leaf = new JsonObject { ["left"] = ContextCompiler.MetadataPrefix + key + "}}", ["operator"] = rule };
                    if (item["value"] is { } value)
                    {
                        leaf["right"] = value.DeepClone();
                    }

                    yield return leaf;
                }
            }
        }

        private static JsonObject Settings(JsonObject stage, params string[] without)
        {
            var settings = new JsonObject();
            foreach (var (key, value) in stage)
            {
                if (!without.Contains(key))
                {
                    settings[key] = value?.DeepClone();
                }
            }

            return settings;
        }

        private static void Copy(JsonObject from, JsonObject to, params string[] names)
        {
            foreach (var name in names)
            {
                if (from[name] is { } value)
                {
                    to[name] = value.DeepClone();
                }
            }
        }

        /// <summary>A model target as a field holds it: as written where the compiler reads it back the same, otherwise as <c>{ "target" }</c>.</summary>
        private static void Model(JsonNode? value, JsonObject config, string name, string kind = "chat")
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out var target))
            {
                return;
            }

            config[name] = ModelTargets.Of(JsonElement.Parse(v.ToJsonString()), kind) == target ? target : new JsonObject { ["target"] = target };
        }

        private static JsonElement Element(JsonNode node) => JsonElement.Parse(node.ToJsonString());
    }
}
