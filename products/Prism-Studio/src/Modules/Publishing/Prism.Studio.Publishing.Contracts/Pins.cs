using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Plans;

namespace Prism.Studio.Publishing;

/// <summary>What a version was built from (L04, section 8): each name a document resolved, with the version or hash it was resolved to. A version
/// stores its pins in <c>design_versions.pins</c>, and never changes them: a later publication of a target is not seen by a version pinned before
/// it. Two resolutions of one document that give equal pins give equal plans.</summary>
public sealed record Pins
{
    /// <summary>The designs, by slug, with the version number each was resolved to.</summary>
    public IReadOnlyDictionary<string, int> Designs { get; init; } = FrozenDictionary<string, int>.Empty;

    /// <summary>The tools, by slug, with their registration hash.</summary>
    public IReadOnlyDictionary<string, string> Tools { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The MCP servers, by slug, with the hash of the accepted tool list.</summary>
    public IReadOnlyDictionary<string, string> McpServers { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The skills, by slug, with their version.</summary>
    public IReadOnlyDictionary<string, string> Skills { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The prompts, by slug, with their version number.</summary>
    public IReadOnlyDictionary<string, int> Prompts { get; init; } = FrozenDictionary<string, int>.Empty;

    /// <summary>The guardrail choices, by slug, with their registration hash.</summary>
    public IReadOnlyDictionary<string, string> Guardrails { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The registration hashes of the guardrails the workspace required, in order.</summary>
    public IReadOnlyList<string> RequiredGuardrails { get; init; } = [];

    /// <summary>The sandbox profiles, by slug, with their registration hash.</summary>
    public IReadOnlyDictionary<string, string> Sandboxes { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The context layers, by the design's slug, with the version each was resolved to.</summary>
    public IReadOnlyDictionary<string, int> ContextLayers { get; init; } = FrozenDictionary<string, int>.Empty;

    /// <summary>The model targets, as written, each checked to exist.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>The credentials and secrets, by name, each checked to exist.</summary>
    public IReadOnlyList<string> Credentials { get; init; } = [];

    /// <summary>The canonical JSON of the pins, which a version stores.</summary>
    public JsonNode ToJson() => JsonNode.Parse(Canonical.Bytes(JsonSerializer.SerializeToNode(this, PlanJson.Options)))!;

    /// <summary>The pins' hash, which step 2 of a publication compares with the latest version's to answer <c>unchanged</c>.</summary>
    public string Hash() => Canonical.Hash(ToJson());

    /// <summary>Reads stored pins.</summary>
    public static Pins Read(string json) => JsonSerializer.Deserialize<Pins>(json, PlanJson.Options) ?? new Pins();
}
