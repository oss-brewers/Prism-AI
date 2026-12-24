using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Stores</c> (design 02, section 11): the in-memory stores' capacities are positive.</summary>
internal static class StoresOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Stores";

    public static IEnumerable<ConfigurationError> Collect(StoresOptions? options, string prefix)
    {
        if (options?.InMemory is not { } memory)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, "InMemory"), "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        var inMemory = Key(prefix, "InMemory");
        foreach (var (name, value) in new[] { (nameof(memory.MaxRunsPerTenant), memory.MaxRunsPerTenant), (nameof(memory.MaxSessionsPerTenant), memory.MaxSessionsPerTenant) })
        {
            if (value <= 0)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(inMemory, name), $"The capacity is {Show(value)}, which is not positive.", "Set it above zero, such as 10000.");
            }
        }
    }
}
