using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Spikes.Net;

// Lifted from Prism-RAG tests/PrismRag.Plugins.Tools.Tests/ToolNodeTests.cs: ToolHosts.Services, which McpRig uses. What changed is marked
// "Spike:". The rest of ToolHosts (the node catalogue and the canvas helpers) belongs to Prism-RAG's canvas nodes: left behind.
namespace Prism.Agents.Spikes.Mcp.Tests;

internal static class ToolHosts
{
    public static ServiceProvider Services(bool allowPrivate, Action<IServiceCollection>? more = null, params string[] allowedHosts)
    {
        var settings = new Dictionary<string, string?> { [$"{OutboundHttpOptions.Section}:AllowPrivateNetworks"] = allowPrivate ? "true" : "false", [$"{OutboundHttpOptions.Section}:Timeout"] = "00:00:10" };
        for (var i = 0; i < allowedHosts.Length; i++)
        {
            settings[$"{OutboundHttpOptions.Section}:AllowedHosts:{i}"] = allowedHosts[i];
        }

        var services = new ServiceCollection();
        services.AddGuardedHttp(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        // Spike: "services.AddSingleton<AgentFactory>();" removed: Prism-RAG's agent factory, which the canvas node tests use.
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }
}
