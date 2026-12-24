using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Sandbox;
using Prism.Agents.Sandbox.Container;

namespace Prism.Agents;

/// <summary>Registers the container sandbox provider (design 10, section 7; design 01, section 11).</summary>
public static class ContainerSandboxBuilderExtensions
{
    /// <summary>Adds the container sandbox provider as an <see cref="ISandboxProvider"/>, with its settings from
    /// <c>Prism:Agents:Sandbox:Container</c>, validated when the host starts, and the sweep of expired containers. The hosts of the PostgreSQL
    /// stores' connection strings in the same configuration join <see cref="ContainerSandboxOptions.DeploymentEndpoints"/>, so that no sandbox's
    /// proxy reaches the database. Calling it again changes the settings and adds nothing else.</summary>
    /// <param name="builder">The builder of Prism-Agents.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddContainerSandbox(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<ContainerSandboxOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.AddOptions<ContainerSandboxOptions>();
        if (!services.Any(d => d.ServiceType == typeof(ContainerSandboxProvider)))
        {
            options.Configure<IServiceProvider>((o, sp) =>
            {
                if ((configuration ?? sp.GetService<IConfiguration>()) is { } source)
                {
                    o.Bind(source);
                    foreach (var host in DatabaseHosts(source).Where(h => !o.DeploymentEndpoints.Contains(h, StringComparer.OrdinalIgnoreCase)))
                    {
                        o.DeploymentEndpoints.Add(host);
                    }
                }
            });
            options.ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ContainerSandboxOptions>, ContainerSandboxOptionsValidator>());
            services.AddSingleton(sp => new ContainerSandboxProvider(sp.GetRequiredService<IOptions<ContainerSandboxOptions>>().Value, sp.GetService<TimeProvider>()));
            services.AddSingleton<ISandboxProvider>(sp => sp.GetRequiredService<ContainerSandboxProvider>());
            services.AddSingleton<IHostedService, ContainerSandboxSweeper>();
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return builder;
    }

    // The hosts of the PostgreSQL stores' connection strings (Host or Server, each a list of host[:port]), read without the driver.
    private static IEnumerable<string> DatabaseHosts(IConfiguration configuration)
    {
        const string Section = "Prism:Agents:Stores:PostgreSql";
        var connections = configuration.GetSection(Section + ":TenantConnectionStrings").GetChildren().Select(c => c.Value).Append(configuration[Section + ":ConnectionString"]);
        foreach (var connection in connections.OfType<string>())
        {
            foreach (var pair in connection.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0 && pair[..equals].Trim() is var key && (key.Equals("Host", StringComparison.OrdinalIgnoreCase) || key.Equals("Server", StringComparison.OrdinalIgnoreCase)))
                {
                    foreach (var host in pair[(equals + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        yield return host;
                    }
                }
            }
        }
    }
}
