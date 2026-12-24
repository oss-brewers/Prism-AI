using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Mcp;

/// <summary>The directory of a tenant's own MCP servers (design 09, section 2; design 06, section 7; WP-2.7's note): the registrations a tenant
/// keeps in <see cref="ToolPolicy.McpServers"/>, narrowed to the hosts the deployment lists (<c>Prism:Agents:Tools:McpServerHosts</c>), made
/// into the registrations <see cref="McpToolProvider.CreateAsync"/> takes: Streamable HTTP, the tenant's credential scope, the tenant's risk
/// class, tools and pin. Read from the tenant's current settings, so that a change applies to the next provider made.</summary>
public static class TenantMcpServers
{
    /// <summary>The tenant's servers in effect: those its settings register at a host the deployment lists.</summary>
    /// <param name="services">The host's services: the tenant store and <c>Prism:Agents</c>.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The registrations, by the tenant's names.</returns>
    public static async ValueTask<IReadOnlyList<McpServerRegistration>> ListAsync(IServiceProvider services, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        var settings = await services.GetRequiredService<ITenantStore>().ReadSettingsAsync(tenant, null, ct);
        var hosts = services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Tools.McpServerHosts ?? [];
        return [.. (settings?.Settings.Tools?.McpServers ?? []).Where(s => s?.Url is { IsAbsoluteUri: true } url && Listed(hosts, url.IdnHost)).Select(Registration)];
    }

    /// <summary>A provider of the tools of one of the tenant's own servers, listed as the tenant (<see cref="McpToolProvider.CreateAsync"/>).</summary>
    /// <param name="services">The host's services, with <c>AddMcpTools</c>.</param>
    /// <param name="tenant">The tenant whose server it is.</param>
    /// <param name="server">The server's name in the tenant's settings.</param>
    /// <param name="ct">Cancels the listing.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="AgentException"><c>tool.not_available</c> when the tenant has no such server, or the deployment does not list its host.</exception>
    public static async Task<McpToolProvider> CreateProviderAsync(IServiceProvider services, TenantId tenant, string server, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        var registration = (await ListAsync(services, tenant, ct)).FirstOrDefault(r => string.Equals(r.Name, server, StringComparison.Ordinal))
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ToolNotAvailable,
                $"The tenant '{tenant}' has no MCP server '{server}' at a host the deployment lists (Prism:Agents:Tools:McpServerHosts)."));
        return await McpToolProvider.CreateAsync(registration, services.GetRequiredService<McpConnectionPool>(), tenant, ct);
    }

    /// <summary>The registration of a tenant's server: Streamable HTTP, secrets in the tenant's scope.</summary>
    /// <param name="server">The tenant's server.</param>
    /// <returns>The registration.</returns>
    public static McpServerRegistration Registration(TenantMcpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new McpServerRegistration
        {
            Name = server.Name,
            Transport = McpTransportKind.StreamableHttp,
            Url = server.Url,
            Headers = server.Headers,
            CredentialScope = McpCredentialScope.Tenant,
            DefaultRisk = server.DefaultRisk,
            AllowedTools = server.AllowedTools,
            PinnedToolsHash = server.PinnedToolsHash,
        };
    }

    private static bool Listed(IEnumerable<string> hosts, string host) => hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).Any(allowed =>
        string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase)
        || (allowed.StartsWith("*.", StringComparison.Ordinal) && host.Length > allowed.Length - 1 && host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)));
}
