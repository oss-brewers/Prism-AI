using Prism.Agents.Configuration;

namespace Prism.Agents.Definition;

/// <summary>The rules of a run's limits (design 04, section 6; AGT-4): each is positive and finite, the cost only may be unset, and none is
/// above its ceiling.</summary>
internal static class RunLimitsRules
{
    public static IEnumerable<ConfigurationError> Check(RunLimits limits, RunLimits? ceiling, string prefix)
    {
        ArgumentNullException.ThrowIfNull(limits);
        foreach (var (name, value, top) in Values(limits, ceiling ?? limits))
        {
            var key = ConfigurationErrors.Key(prefix, name);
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
                yield return new(AgentErrorCodes.LimitsInvalid, key, $"The limit is {ConfigurationErrors.Show(value)}, which is not positive and finite.",
                    name == nameof(RunLimits.MaxCost) ? "Set it above zero, or leave it unset for no cost budget." : "Set it above zero; no limit can be removed.");
            }
            else if (ceiling is not null && top is not null && (value is null || value.CompareTo(top) > 0))
            {
                yield return new(AgentErrorCodes.LimitsAboveCeiling, key,
                    value is null
                        ? $"The limit is unset, and the ceiling is {ConfigurationErrors.Show(top)}."
                        : $"The limit is {ConfigurationErrors.Show(value)}, above its ceiling of {ConfigurationErrors.Show(top)}.",
                    $"Set it to at most {ConfigurationErrors.Show(top)}, or raise the ceiling (Prism:Agents:Limits:Ceiling:{name}) on purpose.");
            }
        }
    }

    private static IEnumerable<(string Name, IComparable? Value, IComparable? Ceiling)> Values(RunLimits a, RunLimits b) =>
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
