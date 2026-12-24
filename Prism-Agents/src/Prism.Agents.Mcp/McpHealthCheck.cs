using System.Globalization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Prism.Agents.Diagnostics;

namespace Prism.Agents.Mcp;

/// <summary><c>prism-agents-mcp</c> (design 11, section 7; WP-2.7's hand-off to WP-8.4): degraded while the last connection the pool tried to an MCP
/// server could not be made, healthy once a connection to it is made again. An MCP server is optional: its outage takes its tools away and nothing
/// else, so the check is never worse than degraded. It reads what the pool recorded and connects to nothing itself, so it costs no call and needs
/// no tenant's credential; its description names the servers as the operator registered them, never an address or a credential.</summary>
internal sealed class McpHealthCheck(McpConnectionPool pool) : IComponentHealthCheck
{
    public string Name => "prism-agents-mcp";

    public bool Required => false;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var down = pool.UnreachableServers.OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
        return Task.FromResult(down.Count == 0
            ? HealthCheckResult.Healthy(string.Create(CultureInfo.InvariantCulture, $"{pool.Connections} connection(s) to MCP servers are open; none failed at its last attempt."))
            : HealthCheckResult.Degraded(string.Create(CultureInfo.InvariantCulture,
                $"The MCP server(s) {string.Join(", ", down.Select(e => e.Key))} could not be reached at the last attempt: their tools are unavailable.")));
    }
}
