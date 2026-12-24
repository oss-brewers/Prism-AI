using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Diagnostics;
using Prism.Agents.Mcp;

namespace Prism.Agents;

/// <summary>Registers the MCP client (design 06, section 7; design 01, section 11).</summary>
public static class McpBuilderExtensions
{
    /// <summary>Adds the MCP client: its settings from <c>Prism:Agents:Mcp</c>, validated when the host starts; the <see cref="McpConnectionPool"/>,
    /// which connects through the outbound guard and the host's secret provider; and the reaper of idle and aged connections. A server's tools
    /// are then given to an agent with <see cref="McpToolProvider.CreateAsync"/> and <c>AddTools(provider)</c>. Calling it again changes the
    /// settings and adds nothing else.</summary>
    /// <param name="builder">The builder of Prism-Agents.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddMcpTools(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<McpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.AddOptions<McpOptions>();
        if (!services.Any(d => d.ServiceType == typeof(McpConnectionPool)))
        {
            options.Configure<IServiceProvider>((o, sp) =>
            {
                if ((configuration ?? sp.GetService<IConfiguration>()) is { } source)
                {
                    o.Bind(source.GetSection(McpOptions.SectionName));
                }
            });
            options.ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<McpOptions>, McpOptionsValidator>());
            services.AddSingleton(sp => new McpConnectionPool(
                new McpClientConnector(sp, sp.GetRequiredService<IOptions<McpOptions>>(), sp.GetRequiredService<IOptions<PrismAgentsOptions>>(), sp.GetService<ILoggerFactory>()),
                sp,
                sp.GetRequiredService<IOptions<McpOptions>>(),
                sp.GetRequiredService<IOptions<PrismAgentsOptions>>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<ILogger<McpConnectionPool>>()));
            // An MCP server is an optional dependency (design 11, section 7; WP-8.4): its outage degrades the instance and never makes it unready.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, McpHealthCheck>());
            services.AddSingleton<IHostedService>(sp => new McpConnectionReaper(sp.GetRequiredService<McpConnectionPool>(), sp.GetRequiredService<IOptions<McpOptions>>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System, sp.GetService<ILogger<McpConnectionReaper>>()));
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return builder;
    }
}
