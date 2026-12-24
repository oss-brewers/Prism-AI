using System.Text.Json;

namespace Prism.Agents.Storage;

/// <summary>A context item to record: what one context provider supplied for one step (design 02, section 4.5).</summary>
public sealed record NewContextItem
{
    /// <summary>The step the item was supplied for.</summary>
    public required int Step { get; init; }

    /// <summary>The provider's key in the agent's definition.</summary>
    public required string ProviderKey { get; init; }

    /// <summary>The provider's cadence.</summary>
    public required ContextCadence Cadence { get; init; }

    /// <summary>What the provider supplied, as the runtime records it.</summary>
    public required JsonElement Content { get; init; }

    /// <summary>The source of each passage, where the provider names them (CTX-7).</summary>
    public JsonElement? Sources { get; init; }

    /// <summary>Its size in tokens, where counted.</summary>
    public int? Tokens { get; init; }

    /// <summary>When it was supplied.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
