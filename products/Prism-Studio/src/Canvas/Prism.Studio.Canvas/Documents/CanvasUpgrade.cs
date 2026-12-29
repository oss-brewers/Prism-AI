using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas;

/// <summary>A design that an upgrade needs and the Design module creates in the same solution, in the transaction that saves the upgraded
/// draft (L03, section 5, step 3).</summary>
/// <param name="Slug">The design's slug in the solution; unique among the designs this upgrade asks for.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">The name a person reads.</param>
/// <param name="Document">Its document, of schema 2.0.</param>
/// <param name="FromNode">The node of the upgraded document that named it.</param>
public sealed record PendingDesign(string Slug, CanvasKind Kind, string Name, JsonObject Document, string FromNode);

/// <summary>Something an upgrade could not carry over by itself, for the builder's checklist.</summary>
/// <param name="Key">The message key: <c>upgrade.dataset_unbound</c>, <c>upgrade.binding_missing</c>, <c>upgrade.team_created</c> or
/// <c>upgrade.agent_created</c>.</param>
/// <param name="NodeId">The node it concerns, if any.</param>
/// <param name="Pointer">Where, as a JSON Pointer into the upgraded document.</param>
public sealed record UpgradeAttention(string Key, string? NodeId, string Pointer)
{
    /// <summary>The message's arguments.</summary>
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>What the caller knows that an upgrade of a context layer needs (L03, section 5, steps 5 and 6).</summary>
public sealed record UpgradeContext
{
    /// <summary>The dataset the pipeline was used with, which its <c>dataset</c> node is bound to; null leaves the node unbound.</summary>
    public string? Dataset { get; init; }

    /// <summary>The workspace's binding when it has exactly one; null leaves <c>settings.binding</c> for the checklist.</summary>
    public string? Binding { get; init; }
}

/// <summary>An upgraded document, the steps applied, the designs it needs and what needs the builder's attention; or why it could not be
/// upgraded.</summary>
public sealed record UpgradeResult
{
    /// <summary>The document of the current schema; the original is not changed. Null when <see cref="Problem"/> is set.</summary>
    public JsonObject? Document { get; init; }

    /// <summary>The schema version the document had; null when it had none.</summary>
    public string? FromVersion { get; init; }

    /// <summary>The steps applied, in order, as <c>1.0-2.0/&lt;n&gt;</c> with what each did; empty for a document of the current schema.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>The designs the upgraded document names and the solution does not have yet.</summary>
    public IReadOnlyList<PendingDesign> PendingDesigns { get; init; } = [];

    /// <summary>What could not be carried over by itself.</summary>
    public IReadOnlyList<UpgradeAttention> Attention { get; init; } = [];

    /// <summary>Why the document cannot be upgraded: <c>CNV-101</c> (not an object) or <c>CNV-102</c> (a version no step reads).</summary>
    public CanvasReadProblem? Problem { get; init; }

    /// <summary>True when a step was applied.</summary>
    public bool Upgraded => Steps.Count > 0;
}

/// <summary>Brings a document of an earlier schema to the current one (T5.2; L03, section 5): a chain of pure steps, each from one version
/// to the next. Only 1.0 to 2.0 exists. Each step is idempotent, and a document of the current schema is returned unchanged with no step.
/// A row of <c>design_versions</c> is never upgraded: its artefact was built from its own document.</summary>
public static class CanvasUpgrade
{
    /// <summary>The versions an upgrade starts from, oldest first.</summary>
    public static IReadOnlyList<string> From { get; } = ["1.0"];

    private static readonly FrozenDictionary<string, string> StageTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["parser"] = "parse",
        ["chunker.token"] = "chunk",
        ["chunker.title"] = "chunk",
        ["transformer"] = "enrich",
        ["compiler"] = "compile",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> EmbeddingKeys = FrozenSet.Create(StringComparer.Ordinal, "embedding", "embeddingModel", "model", "dimensions");

    /// <summary>Upgrades a document to the current schema. It never throws for a malformed document: the reason is in
    /// <see cref="UpgradeResult.Problem"/>.</summary>
    public static UpgradeResult ToCurrent(JsonNode? document, UpgradeContext? context = null)
    {
        if (document is not JsonObject source)
        {
            return new UpgradeResult { Problem = new CanvasReadProblem("CNV-101", string.Empty, "A document is a JSON object.") };
        }

        var version = source["schemaVersion"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        if (version == CanvasDocument.CurrentSchemaVersion)
        {
            return new UpgradeResult { Document = source, FromVersion = version };
        }

        if (version != "1.0")
        {
            return new UpgradeResult
            {
                FromVersion = version,
                Problem = new CanvasReadProblem("CNV-102", "/schemaVersion", version is null
                    ? "The document has no schema version."
                    : string.Format(CultureInfo.InvariantCulture, "The schema version {0} is not one this release upgrades; it upgrades {1}.", version, string.Join(", ", From))),
            };
        }

        var upgrade = new Upgrade((JsonObject)source.DeepClone(), context ?? new UpgradeContext());
        upgrade.Run();
        return new UpgradeResult
        {
            Document = upgrade.Document,
            FromVersion = version,
            Steps = upgrade.Steps,
            PendingDesigns = upgrade.Pending,
            Attention = upgrade.Attention,
        };
    }

    /// <summary>Applies one step of 1.0 to 2.0 by its number (1 to 7) to a copy of a document whose kind in 1.0 was <paramref name="origin"/>,
    /// and says whether the document changed; for the tests of each step's idempotence.</summary>
    internal static (JsonObject Document, bool Changed) Step(int number, JsonObject document, string origin, UpgradeContext? context = null)
    {
        var upgrade = new Upgrade((JsonObject)document.DeepClone(), context ?? new UpgradeContext(), origin);
        upgrade.Apply(number);
        return (upgrade.Document, !JsonNode.DeepEquals(document, upgrade.Document));
    }

    /// <summary>A design's slug from a name: lower case, letters, digits and single hyphens, at most 60 characters.</summary>
    internal static string Slug(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        slug = slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
        return slug.Length == 0 ? "design" : slug;
    }

    private sealed class Upgrade(JsonObject document, UpgradeContext context, string? origin = null)
    {
        private readonly string _origin = origin ?? (document["kind"] is JsonValue k && k.TryGetValue<string>(out var kind) ? kind : string.Empty);
        private readonly HashSet<string> _slugs = new(StringComparer.Ordinal);

        public JsonObject Document { get; } = document;

        public List<string> Steps { get; } = [];

        public List<PendingDesign> Pending { get; } = [];

        public List<UpgradeAttention> Attention { get; } = [];

        private bool IsFlow => _origin == "agent";

        private bool IsContext => _origin == "pipeline";

        public void Run()
        {
            for (var number = 1; number <= 7; number++)
            {
                Apply(number);
            }
        }

        // Applies a step and lists it when it applied. Step 4 is listed, though it changes nothing, so that the builder is told.
        public void Apply(int number)
        {
            var (changed, what) = number switch
            {
                1 => (VersionAndSettings(), "schemaVersion 2.0 and settings"),
                2 => (Kind(), "kind renamed"),
                3 => (IsFlow && Teams(Document, "/nodes"), "multi-agent nodes became team nodes"),
                4 => (IsFlow && HasAgents(Document), "agent nodes kept inline"),
                5 => (IsContext && Stages(), "pipeline nodes became stages"),
                6 => (IsContext && Binding(), "settings.binding"),
                7 => (Credentials(), "credential on secret environment entries"),
                _ => throw new ArgumentOutOfRangeException(nameof(number), number, "The steps of 1.0 to 2.0 are 1 to 7."),
            };

            if (changed)
            {
                Steps.Add(string.Create(CultureInfo.InvariantCulture, $"1.0-2.0/{number} {what}"));
            }
        }

        // Step 1: the version, and an empty settings.
        private bool VersionAndSettings()
        {
            var changed = !(Document["schemaVersion"] is JsonValue v && v.TryGetValue<string>(out var s) && s == CanvasDocument.CurrentSchemaVersion);
            Document["schemaVersion"] = CanvasDocument.CurrentSchemaVersion;
            if (Document["settings"] is not JsonObject)
            {
                Document["settings"] = new JsonObject();
                changed = true;
            }

            return changed;
        }

        // Step 2: agent is flow, pipeline is context.
        private bool Kind()
        {
            var target = _origin switch
            {
                "agent" => "flow",
                "pipeline" => "context",
                _ => null,
            };

            if (target is null || (Document["kind"] is JsonValue v && v.TryGetValue<string>(out var s) && s == target))
            {
                return false;
            }

            Document["kind"] = target;
            return true;
        }

        // Step 3: a multi-agent node is a team node naming a team design, with an agent design for each member (in any body as well).
        private bool Teams(JsonObject graph, string prefix)
        {
            var changed = false;
            var nodes = graph["nodes"] as JsonArray ?? [];
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not JsonObject node)
                {
                    continue;
                }

                if (TypeOf(node) == "multi-agent")
                {
                    Team(node, $"{prefix}/{i}");
                    changed = true;
                }

                if (node["body"] is JsonObject body)
                {
                    changed |= Teams(body, $"{prefix}/{i}/body/nodes");
                }
            }

            return changed;
        }

        private void Team(JsonObject node, string pointer)
        {
            var id = IdOf(node);
            var config = node["config"] as JsonObject ?? [];
            var name = node["name"] is JsonValue n && n.TryGetValue<string>(out var given) && given.Length > 0 ? given : id;
            var pattern = config["mode"] is JsonValue m && m.TryGetValue<string>(out var mode) && mode is "concurrent" or "handoff" ? mode : "sequential";
            var members = (config["agents"] as JsonArray ?? []).Select(a => a is JsonValue av && av.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            var teamSlug = Unique(Slug(name) + "-team");

            var memberNodes = new JsonArray();
            var memberEdges = new JsonArray();
            string? previous = null;
            for (var index = 0; index < members.Count; index++)
            {
                var agentSlug = Unique(Slug(members[index]));
                var agentDocument = new JsonObject
                {
                    ["schemaVersion"] = CanvasDocument.CurrentSchemaVersion,
                    ["kind"] = "agent",
                    ["settings"] = new JsonObject(),
                    ["nodes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "agent",
                        ["type"] = "agent",
                        ["name"] = members[index],
                        ["config"] = new JsonObject { ["model"] = "default" },
                        ["x-upgraded-from"] = new JsonObject { ["agent"] = members[index] },
                    }),
                    ["edges"] = new JsonArray(),
                };
                Pending.Add(new PendingDesign(agentSlug, CanvasKind.Agent, members[index], agentDocument, id));
                Attention.Add(new UpgradeAttention("upgrade.agent_created", id, pointer) { Arguments = Args(("design", agentSlug), ("agent", members[index])) });

                var memberId = string.Create(CultureInfo.InvariantCulture, $"member-{index + 1}");
                memberNodes.Add(new JsonObject { ["id"] = memberId, ["type"] = pattern == "handoff" && index == 0 ? "entry" : "member", ["config"] = new JsonObject { ["design"] = agentSlug } });
                if (pattern == "sequential" && previous is not null)
                {
                    memberEdges.Add(new JsonObject { ["from"] = previous, ["to"] = memberId });
                }
                else if (pattern == "handoff" && index > 0)
                {
                    memberEdges.Add(new JsonObject { ["from"] = "member-1", ["to"] = memberId });
                }

                previous = memberId;
            }

            if (pattern == "concurrent")
            {
                memberNodes.Add(new JsonObject { ["id"] = "combine", ["type"] = "combine", ["config"] = new JsonObject { ["rule"] = "concatenate" } });
                foreach (var member in memberNodes.OfType<JsonObject>().Where(n => TypeOf(n) == "member").Select(IdOf).ToList())
                {
                    memberEdges.Add(new JsonObject { ["from"] = member, ["to"] = "combine" });
                }
            }

            var teamDocument = new JsonObject
            {
                ["schemaVersion"] = CanvasDocument.CurrentSchemaVersion,
                ["kind"] = "team",
                ["settings"] = new JsonObject { ["pattern"] = pattern },
                ["nodes"] = memberNodes,
                ["edges"] = memberEdges,
            };
            Pending.Add(new PendingDesign(teamSlug, CanvasKind.Team, name, teamDocument, id));
            Attention.Add(new UpgradeAttention("upgrade.team_created", id, pointer) { Arguments = Args(("design", teamSlug), ("pattern", pattern)) });

            // The node keeps its id, name and what it did not configure in its members; it now names the team.
            var kept = new JsonObject { ["design"] = teamSlug };
            foreach (var (key, value) in config.Where(p => p.Key is not ("mode" or "agents" or "model")).ToList())
            {
                kept[key] = value?.DeepClone();
            }

            node["type"] = "team";
            node["config"] = kept;
        }

        private static bool HasAgents(JsonObject graph) =>
            (graph["nodes"] as JsonArray ?? []).OfType<JsonObject>().Any(n => TypeOf(n) == "agent" || (n["body"] is JsonObject body && HasAgents(body)));

        // Step 5: begin is a dataset node; the pipeline's nodes are the stages of 2.0; an indexer is embed followed by index.
        private bool Stages()
        {
            var changed = false;
            var nodes = Document["nodes"] as JsonArray ?? [];
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not JsonObject node)
                {
                    continue;
                }

                var type = TypeOf(node);
                var config = node["config"] as JsonObject;
                if (type == "begin")
                {
                    node["type"] = "dataset";
                    var bound = new JsonObject();
                    if (context.Dataset is { Length: > 0 } dataset)
                    {
                        bound["dataset"] = dataset;
                    }
                    else
                    {
                        Attention.Add(new UpgradeAttention("upgrade.dataset_unbound", IdOf(node), $"/nodes/{i}/config"));
                    }

                    node["config"] = bound;
                    changed = true;
                }
                else if (StageTypes.TryGetValue(type, out var stage))
                {
                    node["type"] = stage;
                    if (type.StartsWith("chunker.", StringComparison.Ordinal))
                    {
                        var chunk = config is null ? new JsonObject() : (JsonObject)config.DeepClone();
                        chunk["chunker"] = type["chunker.".Length..];
                        node["config"] = chunk;
                    }

                    changed = true;
                }
                else if (type == "indexer")
                {
                    Indexer(nodes, i, node, config);
                    changed = true;
                    i++;
                }
            }

            return changed;
        }

        private void Indexer(JsonArray nodes, int index, JsonObject node, JsonObject? config)
        {
            var id = IdOf(node);
            var embedId = FreeId(id + "-embed");
            var embedConfig = new JsonObject();
            var indexConfig = new JsonObject();
            foreach (var (key, value) in config ?? [])
            {
                (EmbeddingKeys.Contains(key) ? embedConfig : indexConfig)[key] = value?.DeepClone();
            }

            var embed = new JsonObject { ["id"] = embedId, ["type"] = "embed" };
            if (embedConfig.Count > 0)
            {
                embed["config"] = embedConfig;
            }

            node["type"] = "index";
            if (indexConfig.Count > 0)
            {
                node["config"] = indexConfig;
            }
            else
            {
                node.Remove("config");
            }

            nodes.Insert(index, embed);

            // What entered the indexer enters embed, which enters index.
            var edges = Document["edges"] as JsonArray ?? [];
            foreach (var edge in edges.OfType<JsonObject>().Where(e => To(e) == id))
            {
                edge["to"] = embedId;
            }

            edges.Add(new JsonObject { ["from"] = embedId, ["to"] = id });
            if (Document["layout"] is JsonObject layout && layout[id] is JsonObject at)
            {
                var position = (JsonObject)at.DeepClone();
                if (position["x"] is JsonValue x && x.TryGetValue<double>(out var left))
                {
                    position["x"] = left - 200;
                }

                layout[embedId] = position;
            }
        }

        // Step 6: the context layer's binding, when the workspace has one.
        private bool Binding()
        {
            var settings = Document["settings"] as JsonObject ?? [];
            Document["settings"] = settings;
            if (settings["binding"] is JsonValue existing && existing.TryGetValue<string>(out var bound) && bound.Length > 0)
            {
                return false;
            }

            if (context.Binding is { Length: > 0 } binding)
            {
                settings["binding"] = binding;
                return true;
            }

            if (!Attention.Any(a => a.Key == "upgrade.binding_missing"))
            {
                Attention.Add(new UpgradeAttention("upgrade.binding_missing", null, "/settings"));
            }

            return false;
        }

        // Step 7: a secret environment entry names its credential: its own key, where 1.0 looked its value up.
        private bool Credentials()
        {
            var changed = false;
            foreach (var entry in (Document["variables"]?["environment"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (entry["secret"] is JsonValue s && s.GetValueKind() == JsonValueKind.True && entry["credential"] is null && entry["key"] is JsonValue key)
                {
                    entry["credential"] = key.GetValue<string>();
                    changed = true;
                }
            }

            return changed;
        }

        private string Unique(string slug)
        {
            var candidate = slug;
            for (var n = 2; !_slugs.Add(candidate); n++)
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{slug}-{n}");
            }

            return candidate;
        }

        private string FreeId(string id)
        {
            var taken = AllIds(Document).ToHashSet(StringComparer.Ordinal);
            var candidate = id;
            for (var n = 2; taken.Contains(candidate); n++)
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{id}-{n}");
            }

            return candidate;
        }

        private static IEnumerable<string> AllIds(JsonObject graph) =>
            (graph["nodes"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(n => n["body"] is JsonObject body ? [IdOf(n), .. AllIds(body)] : new[] { IdOf(n) });

        private static string TypeOf(JsonObject node) => node["type"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;

        private static string IdOf(JsonObject node) => node["id"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;

        private static string To(JsonObject edge) => edge["to"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;

        private static FrozenDictionary<string, string> Args(params (string Key, string Value)[] pairs) =>
            pairs.ToFrozenDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    }
}
