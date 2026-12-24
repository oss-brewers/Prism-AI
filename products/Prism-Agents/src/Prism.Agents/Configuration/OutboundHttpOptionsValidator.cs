using Prism.Agents.Security;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Http:Outbound</c> (design 06, section 8): finite timeouts (NFR-REL-3), a redirect limit, a positive response
/// limit, and host names in the allow-lists, that of every purpose and those of each.</summary>
internal static class OutboundHttpOptionsValidator
{
    public const string Section = OutboundHttpOptions.Section;

    public static IEnumerable<ConfigurationError> Collect(HttpOptions? options, string prefix)
    {
        if (options?.Outbound is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, options is null ? PrismAgentsOptions.SectionName + ":Http" : prefix, "The section is empty.",
                "Remove the null value, or give the section its settings.");
            yield break;
        }

        var outbound = options.Outbound;
        if (outbound.Timeout <= TimeSpan.Zero || outbound.Timeout > TimeSpan.FromMinutes(10))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(outbound.Timeout)), $"The timeout is {Show(outbound.Timeout)}, which is not above zero and at most 10 minutes.",
                "Set it above zero and at most 00:10:00, such as 00:00:30: every outbound call has a timeout (NFR-REL-3).");
        }

        if (outbound.ConnectTimeout <= TimeSpan.Zero || outbound.ConnectTimeout > outbound.Timeout)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(outbound.ConnectTimeout)),
                $"The connection timeout is {Show(outbound.ConnectTimeout)}, which is not above zero and at most the timeout.", "Set it above zero and at most the timeout, such as 00:00:10.");
        }

        if (outbound.MaxRedirects is < 0 or > 20)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(outbound.MaxRedirects)), $"The redirect limit is {Show(outbound.MaxRedirects)}, which is not from 0 to 20.",
                "Set it from 0 to 20, such as 5.");
        }

        if (outbound.MaxResponseBytes <= 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(outbound.MaxResponseBytes)), "The response limit is not positive.",
                "Set it above zero, such as 10485760 (10 MiB).");
        }

        var hosts = outbound.AllowedHosts ?? [];
        for (var i = 0; i < hosts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(hosts[i]) || Uri.CheckHostName(hosts[i].Trim()) == UriHostNameType.Unknown)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, $"AllowedHosts:{i}"), $"The host is {Show(hosts[i])}, which is not a host name or an address.",
                    "Name the host alone, such as 'ollama.internal', without a scheme, a port or a path.");
            }
        }

        foreach (var (purpose, listed) in outbound.AllowedHostsByPurpose ?? new Dictionary<string, IList<string>>())
        {
            if (string.IsNullOrWhiteSpace(purpose) || purpose.Any(char.IsWhiteSpace))
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, $"AllowedHostsByPurpose:{purpose}"), $"The purpose is {Show(purpose)}, which is not a purpose's name.",
                    "Name a purpose or its family, such as 'sandbox', 'mcp' or 'http_fetch'.");
                continue;
            }

            var names = listed ?? [];
            for (var i = 0; i < names.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(names[i]) || Uri.CheckHostName(names[i].Trim()) == UriHostNameType.Unknown)
                {
                    yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, $"AllowedHostsByPurpose:{purpose}:{i}"), $"The host is {Show(names[i])}, which is not a host name or an address.",
                        "Name the host alone, such as 'executor.internal', without a scheme, a port or a path.");
                }
            }
        }
    }
}
