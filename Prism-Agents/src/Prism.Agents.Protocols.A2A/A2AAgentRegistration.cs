using System.Text.RegularExpressions;
using Prism.Agents.Tools;

namespace Prism.Agents.Protocols.A2A;

/// <summary>A remote agent that an agent may call as a tool over the Agent-to-Agent protocol (design 04, section 10.5; ORC-7): its name, the
/// address it is called at, the binding, the secret references of the headers its requests carry, the risk class and time limit of a call, and
/// the most a call may cost, as declared. Settings hold references to secrets, never secrets (SEC-4). The call goes to this address and no
/// other: the card's own addresses are not followed, since the card is the remote agent's and is not trusted.</summary>
public sealed partial record A2AAgentRegistration
{
    /// <summary>The tool's name, as the model sees it: a lower-case letter, then up to 63 lower-case letters, digits and single underscores.</summary>
    public required string Name { get; init; }

    /// <summary>The address the remote agent is called at: the JSON-RPC route, or the base of the HTTP+JSON routes. An absolute http or https
    /// address, which the outbound guard checks at every connection.</summary>
    public required Uri Url { get; init; }

    /// <summary>The protocol's binding the remote agent is called over. Default: <see cref="A2ABinding.JsonRpc"/>.</summary>
    public A2ABinding Binding { get; init; }

    /// <summary>The address of the remote agent's card; <c>{Url}/.well-known/agent-card.json</c> when null.</summary>
    public Uri? CardUrl { get; init; }

    /// <summary>The headers each request carries, by header name, each the name of a secret that is fetched through the host's secret provider
    /// for each call (SEC-4, SEC-12). Never a value.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>Where the header secrets are resolved: in the calling run's tenant's scope (the default) or the deployment's.</summary>
    public A2ACredentialScope CredentialScope { get; init; }

    /// <summary>The risk class of a call. Required: a tool must have one (TOOL-6). What a remote agent does is not known here, so a call that may
    /// change state should be classed so, and its approval policy follows.</summary>
    public required ToolRisk Risk { get; init; }

    /// <summary>How long a call may take. Its time is the calling step's, so it counts against the calling run's active time; the tool pipeline
    /// cancels the call at this limit. Default: 2 minutes; at most 10 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The most one call may cost, in the deployment's currency, as the operator declares it: the remote agent's spend is outside the
    /// tree of runs and its budget, which cannot see it. The limit is sent with each call (<c>prism/maxCost</c>), and a call from a run with a cost
    /// budget is refused when the run has less than this left, or when no limit is declared. Null declares none.</summary>
    public decimal? MaxCostPerCall { get; init; }

    /// <summary>The largest result the model receives, in bytes. Default: 64 KiB.</summary>
    public int MaxResultBytes { get; init; } = 64 * 1024;

    /// <summary>The problems of the registration, each with the setting it concerns; empty when it is valid.</summary>
    /// <returns>The problems.</returns>
    public IReadOnlyList<ConfigurationError> Validate()
    {
        var problems = new List<ConfigurationError>();
        void Add(string member, string message) => problems.Add(new ConfigurationError(AgentErrorCodes.ConfigurationInvalid,
            $"A2A:{Name}:{member}", $"{member} must be {message}", $"Set {member} of the remote agent's registration as it says."));
        if (Name is null || !NamePattern().IsMatch(Name))
        {
            Add("Name", "a lower-case letter, then up to 63 lower-case letters, digits and single underscores.");
        }

        if (Url is null || !Url.IsAbsoluteUri || (Url.Scheme != Uri.UriSchemeHttps && Url.Scheme != Uri.UriSchemeHttp) || !string.IsNullOrEmpty(Url.UserInfo))
        {
            Add("Url", "an absolute http or https address, with no credentials in it.");
        }

        if (CardUrl is not null && (!CardUrl.IsAbsoluteUri || (CardUrl.Scheme != Uri.UriSchemeHttps && CardUrl.Scheme != Uri.UriSchemeHttp) || !string.IsNullOrEmpty(CardUrl.UserInfo)))
        {
            Add("CardUrl", "an absolute http or https address, with no credentials in it, or null for the card beside Url.");
        }

        if (!Enum.IsDefined(Binding))
        {
            Add("Binding", "JsonRpc or HttpJson.");
        }

        if (!Enum.IsDefined(CredentialScope))
        {
            Add("CredentialScope", "Tenant or Deployment.");
        }

        if (!Enum.IsDefined(Risk))
        {
            Add("Risk", "a risk class.");
        }

        foreach (var (header, secret) in Headers ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(secret))
            {
                Add("Headers", "header names, each with the name of a secret.");
                break;
            }
        }

        if (Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromMinutes(10))
        {
            Add("Timeout", "above zero and at most 10 minutes.");
        }

        if (MaxCostPerCall is <= 0)
        {
            Add("MaxCostPerCall", "above zero, or null to declare none.");
        }

        if (MaxResultBytes is < 1024 or > 16 * 1024 * 1024)
        {
            Add("MaxResultBytes", "between 1 KiB and 16 MiB.");
        }

        return problems;
    }

    /// <summary>The address of the card.</summary>
    internal Uri Card => CardUrl ?? new Uri(Url.AbsoluteUri.TrimEnd('/') + A2AEndpoints.AgentCardPath);

    [GeneratedRegex("^[a-z](?:_?[a-z0-9]){0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>The protocol's binding a remote agent is called over.</summary>
public enum A2ABinding
{
    /// <summary>JSON-RPC 2.0 over HTTP: one route.</summary>
    JsonRpc,

    /// <summary>HTTP+JSON: a route for each operation.</summary>
    HttpJson,
}

/// <summary>Where the secrets of a remote agent's headers are resolved.</summary>
public enum A2ACredentialScope
{
    /// <summary>In the calling run's tenant's scope: each tenant has its own credential.</summary>
    Tenant,

    /// <summary>In the deployment's scope: one credential for every tenant.</summary>
    Deployment,
}
