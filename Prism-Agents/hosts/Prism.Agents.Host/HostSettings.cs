using Microsoft.Extensions.Configuration;

namespace Prism.Agents.Host;

/// <summary>The reference host's own settings, under <c>Prism:Agents:Host</c>: where the routes and the console are, and which claims of a bearer
/// token carry the tenant, the permissions and the operator's reach. Nothing here is a secret.</summary>
public sealed class HostSettings
{
    /// <summary>The section.</summary>
    public const string SectionName = "Prism:Agents:Host";

    /// <summary>The prefix of the server package's routes; the operator console calls them there.</summary>
    public string ApiPrefix { get; set; } = "/agents-api";

    /// <summary>Whether the operator console is served.</summary>
    public bool Console { get; set; } = true;

    /// <summary>The path the console is served under; the image's console is built with <c>/console/</c> as its base.</summary>
    public string ConsolePath { get; set; } = "/console";

    /// <summary>The folder of the built console; <c>wwwroot/console</c> under the content root when empty.</summary>
    public string? ConsoleFiles { get; set; }

    /// <summary>The claim that names the caller's tenant (the suite contract binds the tenant to the principal).</summary>
    public string TenantClaim { get; set; } = "prism_tenant";

    /// <summary>The claim, one per permission, that grants the caller a permission of Prism-Agents (records/wp-3.6-authorization-matrix.md).</summary>
    public string PermissionClaim { get; set; } = "prism_permission";

    /// <summary>The claim that, with the value <c>true</c>, extends the caller's permissions to every tenant and to the system scope.</summary>
    public string OperatorClaim { get; set; } = "prism_operator";

    /// <summary>The operators of the command-line tool in the image (<c>prism-agents ... --operator &lt;name&gt;</c>) whom the host's authoriser grants
    /// every permission: whoever runs the tool in the container already holds the deployment's database credentials. Empty grants none.</summary>
    public List<string> ToolOperators { get; set; } = [];

    /// <summary>Reads the section.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The settings.</returns>
    public static HostSettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var settings = new HostSettings();
        configuration.GetSection(SectionName).Bind(settings);
        return settings;
    }
}
