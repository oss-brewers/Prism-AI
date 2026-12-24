using Microsoft.Extensions.Options;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Limits</c> and <c>Prism:Agents:Limits:Ceiling</c> (design 04, section 6; AGT-4): every limit is positive
/// and finite, and no default is above its ceiling.</summary>
internal sealed class LimitsOptionsValidator : IValidateOptions<LimitsOptions>
{
    public const string Section = PrismAgentsOptions.SectionName + ":Limits";

    public ValidateOptionsResult Validate(string? name, LimitsOptions options) => PrismAgentsOptionsValidator.ToResult(Collect(options, Section));

    public static IEnumerable<ConfigurationError> Collect(LimitsOptions? options, string prefix)
    {
        if (options is null)
        {
            return [new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.")];
        }

        var ceilingPrefix = Key(prefix, nameof(options.Ceiling));
        if (options.Ceiling is null)
        {
            return [.. Positive(options, prefix), new(AgentErrorCodes.ConfigurationInvalid, ceilingPrefix, "The ceiling is empty.", "Remove the null value, or give every limit a ceiling.")];
        }

        var invalid = Positive(options, prefix).Concat(Positive(options.Ceiling, ceilingPrefix)).ToList();
        var invalidKeys = invalid.Select(e => e.Setting).ToHashSet(StringComparer.Ordinal);
        var above = new List<ConfigurationError>();
        foreach (var (name, value, ceiling) in Values(options, options.Ceiling))
        {
            var key = Key(prefix, name);
            var ceilingKey = Key(ceilingPrefix, name);
            if (value is null || ceiling is null || invalidKeys.Contains(key) || invalidKeys.Contains(ceilingKey) || value.CompareTo(ceiling) <= 0)
            {
                continue;
            }

            above.Add(new(AgentErrorCodes.LimitsAboveCeiling, key, $"The limit is {Show(value)}, above its ceiling of {Show(ceiling)} ({ceilingKey}).",
                $"Lower it to at most {Show(ceiling)}, or raise {ceilingKey} on purpose."));
        }

        return [.. invalid, .. above];
    }

    private static IEnumerable<ConfigurationError> Positive(RunLimitsOptions limits, string prefix)
    {
        foreach (var (name, value, _) in Values(limits, limits))
        {
            var invalid = value switch
            {
                null => false,
                TimeSpan t => t <= TimeSpan.Zero || t == TimeSpan.MaxValue,
                decimal d => d <= 0,
                long l => l <= 0,
                int i => i <= 0,
                _ => false,
            };
            if (invalid)
            {
                yield return new(AgentErrorCodes.LimitsInvalid, Key(prefix, name), $"The limit is {Show(value)}, which is not positive and finite.",
                    name == nameof(RunLimitsOptions.MaxCost) ? "Set it above zero, or leave it unset for no cost budget." : "Set it above zero; no limit can be removed.");
            }
        }
    }

    // Every limit, with its value in two sets of limits (the second for the ceiling).
    private static IEnumerable<(string Name, IComparable? Value, IComparable? Other)> Values(RunLimitsOptions a, RunLimitsOptions b) =>
    [
        (nameof(a.MaxSteps), a.MaxSteps, b.MaxSteps),
        (nameof(a.MaxTokens), a.MaxTokens, b.MaxTokens),
        (nameof(a.MaxCost), a.MaxCost, b.MaxCost),
        (nameof(a.MaxActiveTime), a.MaxActiveTime, b.MaxActiveTime),
        (nameof(a.MaxToolCallsPerStep), a.MaxToolCallsPerStep, b.MaxToolCallsPerStep),
        (nameof(a.MaxParallelToolCalls), a.MaxParallelToolCalls, b.MaxParallelToolCalls),
        (nameof(a.MaxDepth), a.MaxDepth, b.MaxDepth),
        (nameof(a.MaxAgents), a.MaxAgents, b.MaxAgents),
        (nameof(a.RepeatedCallLimit), a.RepeatedCallLimit, b.RepeatedCallLimit),
        (nameof(a.MaxOutputRepairs), a.MaxOutputRepairs, b.MaxOutputRepairs),
    ];
}
