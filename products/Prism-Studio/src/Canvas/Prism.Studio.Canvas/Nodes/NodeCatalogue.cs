using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>A node type as the palette offers it to one workspace: present, and enabled or not with the reason.</summary>
/// <param name="Descriptor">The type.</param>
/// <param name="Enabled">False when the workspace lacks a capability the type requires.</param>
/// <param name="DisabledReason">Why it is disabled, when it is.</param>
public sealed record CatalogueEntry(NodeDescriptor Descriptor, bool Enabled = true, string? DisabledReason = null);

/// <summary>The node types that can be drawn, by kind (T5.3; design 03, section 3). A type whose requirement the deployment lacks is absent;
/// one whose requirement the workspace lacks is present and disabled. The validator reads the same catalogue, without the filter.</summary>
public sealed class NodeCatalogue
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly FrozenDictionary<(string TypeId, CanvasKind Kind), NodeDescriptor> _byType;

    /// <summary>Creates the catalogue.</summary>
    /// <exception cref="ArgumentException">Two descriptors declare the same type for one kind.</exception>
    public NodeCatalogue(IEnumerable<NodeDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        Descriptors = [.. descriptors];
        var byType = new Dictionary<(string, CanvasKind), NodeDescriptor>();
        foreach (var descriptor in Descriptors)
        {
            foreach (var kind in descriptor.Kinds)
            {
                if (!byType.TryAdd((descriptor.TypeId, kind), descriptor))
                {
                    throw new ArgumentException($"Two node types declare '{descriptor.TypeId}' for the kind {CanvasSchema.Name(kind)}.", nameof(descriptors));
                }
            }
        }

        _byType = byType.ToFrozenDictionary();
        ETag = Tag(Descriptors);
    }

    /// <summary>A catalogue of the descriptors of some sources, in their order.</summary>
    public static NodeCatalogue From(IEnumerable<INodeDescriptorSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return new NodeCatalogue(sources.SelectMany(source => source.Describe()));
    }

    /// <summary>Every descriptor.</summary>
    public IReadOnlyList<NodeDescriptor> Descriptors { get; }

    /// <summary>The entity tag of the whole catalogue: it changes when a type is added, removed or changed.</summary>
    public string ETag { get; }

    /// <summary>The type a document of a kind names, or null.</summary>
    public NodeDescriptor? Find(string typeId, CanvasKind kind) => _byType.GetValueOrDefault((typeId, kind));

    /// <summary>Every type of a kind, whatever the capabilities: what the validator checks a document against.</summary>
    public IReadOnlyList<NodeDescriptor> Of(CanvasKind kind) => [.. Descriptors.Where(d => d.Kinds.Contains(kind))];

    /// <summary>The types of a kind, or of every kind, as a workspace's palette has them.</summary>
    /// <param name="kind">The kind; null for every kind.</param>
    /// <param name="deployment">What the deployment has: a type that requires something else is absent.</param>
    /// <param name="workspace">What the workspace may use: a type that requires something else is disabled. Null for the deployment's.</param>
    public IReadOnlyList<CatalogueEntry> For(CanvasKind? kind, IReadOnlySet<string> deployment, IReadOnlySet<string>? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        workspace ??= deployment;
        var entries = new List<CatalogueEntry>();
        foreach (var descriptor in Descriptors.Where(d => kind is null || d.Kinds.Contains(kind.Value)))
        {
            if (descriptor.Requires.Any(r => !deployment.Contains(r)))
            {
                continue;
            }

            var missing = descriptor.Requires.FirstOrDefault(r => !workspace.Contains(r));
            entries.Add(missing is null
                ? new CatalogueEntry(descriptor)
                : new CatalogueEntry(descriptor, Enabled: false, DisabledReason: Reason(missing)));
        }

        return entries;
    }

    /// <summary>The entity tag of what <see cref="For"/> answers: it changes with the catalogue and with the capabilities.</summary>
    public string ETagFor(CanvasKind? kind, IReadOnlySet<string> deployment, IReadOnlySet<string>? workspace = null)
    {
        var entries = For(kind, deployment, workspace);
        var state = new JsonObject
        {
            ["catalogue"] = ETag,
            ["kind"] = kind is null ? null : CanvasSchema.Name(kind.Value),
            ["entries"] = new JsonArray([.. entries.OrderBy(e => e.Descriptor.TypeId, StringComparer.Ordinal).Select(e => (JsonNode)new JsonObject
            {
                ["type"] = e.Descriptor.TypeId,
                ["enabled"] = e.Enabled,
            })]),
        };
        return "\"" + Canonical.Hash(state)[..32] + "\"";
    }

    /// <summary>Why a type that requires a capability is disabled in a workspace without it.</summary>
    public static string Reason(string capability) => capability switch
    {
        NodeCapabilities.Sandbox => "This workspace's policy does not allow sandboxes.",
        NodeCapabilities.Context => "This workspace's policy does not allow context layers.",
        NodeCapabilities.Memory => "This workspace's policy does not allow memories.",
        _ => string.Format(CultureInfo.InvariantCulture, "This workspace does not have '{0}'.", capability),
    };

    private static string Tag(IReadOnlyList<NodeDescriptor> descriptors) =>
        Canonical.Hash(JsonSerializer.SerializeToNode(descriptors.OrderBy(d => d.TypeId, StringComparer.Ordinal).ThenBy(d => string.Join(',', d.Kinds)).ToList(), Json));
}
