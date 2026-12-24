using System.Net;
using Prism.Agents.Sandbox;
using Prism.Agents.Security;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Sandbox</c> (design 10, sections 2 to 5): a minimum that is a level and at least shared kernel,
/// positive limits, destinations written as <c>host:port</c> that are not a loopback name or an address the outbound guard refuses, a positive
/// idle limit. A name that resolves into a refused range is refused by the provider's proxy when a sandbox starts.</summary>
internal static class SandboxOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Sandbox";

    public static IEnumerable<ConfigurationError> Collect(SandboxOptions? options, string prefix)
    {
        if (options?.Limits is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, options is null ? prefix : Key(prefix, "Limits"), "The section is empty.",
                "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (options.MinimumIsolation is { } level && (!Enum.IsDefined(level) || level == SandboxIsolation.None))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MinimumIsolation)), $"The level is {Show(level)}, which is not a minimum.",
                "Set it to SharedKernel, UserSpaceKernel or VirtualMachine, or leave it unset for the default of the tenancy mode.");
        }

        foreach (var name in SandboxLimits.FromOptions(options.Limits).NotPositive())
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(Key(prefix, "Limits"), name), "The limit is not positive.", "Set it above zero; no limit can be removed (SBX-6).");
        }

        var destinations = options.AllowedDestinations ?? [];
        for (var i = 0; i < destinations.Count; i++)
        {
            if (!SandboxDestination.TryParse(destinations[i], out var destination))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, $"AllowedDestinations:{i}"), $"The destination is {Show(destinations[i])}, which is not host:port.",
                    "Write it as a host and a port, such as 'pypi.org:443'.");
            }
            else if (Refused(destination.Host))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, $"AllowedDestinations:{i}"),
                    $"The destination {Show(destinations[i])} is a loopback name or an address that is not public, which no sandbox may reach (SBX-5).",
                    "Name a public host; the host machine, the engine, the database and metadata addresses are never reachable from a sandbox.");
            }
        }

        if (options.IdleLimit <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.IdleLimit)), $"The idle limit is {Show(options.IdleLimit)}, which is not positive.",
                "Set it above zero, such as 00:10:00.");
        }
    }

    // A loopback name, or an address literal that the outbound guard refuses.
    private static bool Refused(string host) =>
        host is "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || (IPAddress.TryParse(host, out var address) && !PublicAddress.IsPublic(address));
}
