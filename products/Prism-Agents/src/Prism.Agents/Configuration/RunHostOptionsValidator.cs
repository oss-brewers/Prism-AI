using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:RunHost</c> (design 08, section 2): the in-process host's capacities, retention and attempts are
/// positive, and its retry delay is not negative.</summary>
internal static class RunHostOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":RunHost";

    public static IEnumerable<ConfigurationError> Collect(RunHostOptions? options, string prefix)
    {
        if (options?.InProcess is not { } host)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, options is null ? prefix : Key(prefix, "InProcess"), "The section is empty.",
                "Remove the null value, or give the section its settings.");
            yield break;
        }

        var section = Key(prefix, "InProcess");
        foreach (var (name, value) in new[]
                 {
                     (nameof(host.EventLogCapacity), host.EventLogCapacity), (nameof(host.ReaderBufferCapacity), host.ReaderBufferCapacity),
                     (nameof(host.MaxAttempts), host.MaxAttempts),
                 })
        {
            if (value <= 0)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(section, name), $"The value is {Show(value)}, which is not positive.", "Set it above zero.");
            }
        }

        if (host.FinishedRetention <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(section, nameof(host.FinishedRetention)), $"The retention is {Show(host.FinishedRetention)}, which is not positive.",
                "Set it above zero, such as 00:05:00.");
        }

        if (host.RetryDelay < TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(section, nameof(host.RetryDelay)), $"The delay is {Show(host.RetryDelay)}, which is negative.",
                "Set it to zero or more, such as 00:00:01.");
        }

        if (host.HostInstance is { } hostInstance && string.IsNullOrWhiteSpace(hostInstance))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(section, nameof(host.HostInstance)), "The name is blank.", "Remove it, or give the process a name.");
        }
    }
}
