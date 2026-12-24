using Prism.Agents.Tools;

namespace Prism.Agents;

/// <summary>The deployment's tool policy, under <c>Prism:Agents:Tools</c> (design 09, section 2; design 06). A tenant's tool policy is narrowed
/// to it: the tools allowed are those both allow, and the highest risk class is the lower of the two.</summary>
public sealed class ToolsOptions
{
    /// <summary>The tools the deployment permits, by name; every tool when null.</summary>
    public IList<string>? Allowed { get; set; }

    /// <summary>The highest risk class the deployment permits. Default: <see cref="ToolRisk.Destructive"/>, every class.</summary>
    public ToolRisk MaxRisk { get; set; } = ToolRisk.Destructive;

    /// <summary>How long a call of a tool may take when the tool leaves its <see cref="ToolDescriptor.Timeout"/> at the default of 60 seconds
    /// (design 06, section 4.2). Default: 60 seconds.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The kinds of tool a model's provider runs itself that the deployment permits (design 05, section 10; SBX-15): none by default. A
    /// tenant's <see cref="Tenancy.ToolPolicy.HostedTools"/> may permit only kinds listed here; a hosted tool is offered only where the agent
    /// enables it, the tenant permits its kind and the deployment does too.</summary>
    public IList<HostedToolKind> HostedTools { get; set; } = [];

    /// <summary>The hosts at which a tenant may register an MCP server of its own (<c>TenantSettings.Tools.McpServers</c>; design 09, section 2: a
    /// tenant's servers are the intersection of its list and the deployment's), each a host name compared ignoring case, or <c>*.</c> and a domain
    /// for its subdomains. None by default: a tenant registers no server until the operator lists its host.</summary>
    public IList<string> McpServerHosts { get; set; } = [];
}
