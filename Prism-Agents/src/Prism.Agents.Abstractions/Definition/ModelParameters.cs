using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents;

/// <summary>The parameters of a model call (design 05, section 4; MDL-7), set on an agent and overridden for one run field by field. They are
/// written onto <c>ChatOptions</c>; <see cref="Additional"/> passes a provider's own option through <c>ChatOptions.AdditionalProperties</c>.
/// Equal by value.</summary>
public sealed record ModelParameters
{
    private readonly IReadOnlyList<string>? _stopSequences;
    private readonly IReadOnlyDictionary<string, JsonElement> _additional = new Dictionary<string, JsonElement>();

    /// <summary>The sampling temperature; the model's default when null.</summary>
    public float? Temperature { get; init; }

    /// <summary>The nucleus sampling threshold; the model's default when null.</summary>
    public float? TopP { get; init; }

    /// <summary>The most tokens of output; the model's default when null.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>Sequences that end the output; none when null.</summary>
    public IReadOnlyList<string>? StopSequences { get => _stopSequences; init => _stopSequences = value is null ? null : Frozen.List(value); }

    /// <summary>The seed of sampling, where the model supports one.</summary>
    public long? Seed { get; init; }

    /// <summary>The reasoning effort, such as <c>low</c> or <c>high</c>, where the model reasons.</summary>
    public string? ReasoningEffort { get; init; }

    /// <summary>Options of a provider's own, passed through by name.</summary>
    public IReadOnlyDictionary<string, JsonElement> Additional { get => _additional; init => _additional = Frozen.Json(value); }

    /// <summary>These parameters overridden field by field: a field that <paramref name="overrides"/> leaves null keeps this value, and an
    /// additional option it names replaces this one of the same name (MDL-7).</summary>
    /// <param name="overrides">The overrides of one run; none when null.</param>
    /// <returns>The parameters in effect.</returns>
    public ModelParameters OverriddenBy(ModelParameters? overrides)
    {
        if (overrides is null)
        {
            return this;
        }

        var additional = new Dictionary<string, JsonElement>(Additional, StringComparer.Ordinal);
        foreach (var (name, value) in overrides.Additional)
        {
            additional[name] = value;
        }

        return new ModelParameters
        {
            Temperature = overrides.Temperature ?? Temperature,
            TopP = overrides.TopP ?? TopP,
            MaxOutputTokens = overrides.MaxOutputTokens ?? MaxOutputTokens,
            StopSequences = overrides.StopSequences ?? StopSequences,
            Seed = overrides.Seed ?? Seed,
            ReasoningEffort = overrides.ReasoningEffort ?? ReasoningEffort,
            Additional = additional,
        };
    }

    /// <inheritdoc />
    public bool Equals(ModelParameters? other) =>
        other is not null && Temperature == other.Temperature && TopP == other.TopP && MaxOutputTokens == other.MaxOutputTokens && Seed == other.Seed
        && string.Equals(ReasoningEffort, other.ReasoningEffort, StringComparison.Ordinal)
        && (StopSequences is null ? other.StopSequences is null : other.StopSequences is not null && StopSequences.SequenceEqual(other.StopSequences, StringComparer.Ordinal))
        && Frozen.SameJson(Additional, other.Additional);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Temperature, TopP, MaxOutputTokens, Seed, ReasoningEffort, Additional.Count);
}
