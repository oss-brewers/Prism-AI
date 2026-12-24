using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Spikes.Net;

// Spike: replaces McpToolsPlugin of Prism-RAG (PrismRagPluginBase.Register on IPluginBuilder): a registration method on PrismAgentsBuilder
// (design 01 section 11). The registrations are the plugin's, and the guarded clients are added with them, which Prism-RAG's host did elsewhere.
namespace Prism.Agents.Spikes.Mcp;

/// <summary>The registration of the MCP client.</summary>
public static class McpRegistration
{
    /// <summary>Adds the connector, the pool and the tool source, with the guarded HTTP clients they connect through.</summary>
    public static PrismAgentsBuilder AddMcpTools(this PrismAgentsBuilder builder, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);
        builder.Services.AddGuardedHttp(configuration);
        builder.Services.AddOptions<McpOptions>().Bind(configuration.GetSection(McpOptions.Section));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<IMcpClientConnector, McpClientConnector>();
        builder.Services.TryAddSingleton<McpConnectionPool>();
        builder.Services.TryAddSingleton<IMcpToolSource, McpToolSource>();
        return builder;
    }
}
