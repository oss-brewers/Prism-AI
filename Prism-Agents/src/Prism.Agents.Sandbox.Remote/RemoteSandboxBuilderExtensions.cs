using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Sandbox;
using Prism.Agents.Sandbox.Remote;
using Prism.Agents.Security;
using Prism.Gateway.Hosting;

namespace Prism.Agents;

/// <summary>Registers the remote sandbox provider (design 10, section 8; design 01, section 11).</summary>
public static class RemoteSandboxBuilderExtensions
{
    /// <summary>Adds the remote sandbox provider as an <see cref="ISandboxProvider"/>, with its settings from <c>Prism:Agents:Sandbox:Remote</c>,
    /// validated when the host starts. Its connections are made by the outbound guard's clients, which <c>AddPrismAgents</c> registers, and its
    /// token is read through the host's secret provider. Calling it again changes the settings and adds nothing else.</summary>
    /// <param name="builder">The builder of Prism-Agents.</param>
    /// <param name="configuration">The configuration that holds the section; the host's when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AddRemoteSandbox(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<RemoteSandboxOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var options = services.AddOptions<RemoteSandboxOptions>();
        if (!services.Any(d => d.ServiceType == typeof(RemoteSandboxProvider)))
        {
            options.Configure<IServiceProvider>((o, sp) =>
            {
                if ((configuration ?? sp.GetService<IConfiguration>()) is { } source)
                {
                    o.Bind(source);
                }
            });
            options.ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<RemoteSandboxOptions>, RemoteSandboxOptionsValidator>());
            services.AddSingleton(sp => new RemoteSandboxProvider(sp.GetRequiredService<IOptions<RemoteSandboxOptions>>().Value, sp.GetRequiredService<IGuardedHttpClientFactory>(),
                sp.GetService<ISecretProvider>(), sp.GetService<TimeProvider>(), sp.GetService<ILogger<RemoteSandboxProvider>>()));
            services.AddSingleton<ISandboxProvider>(sp => sp.GetRequiredService<RemoteSandboxProvider>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPlainTextConnectionSource, RemoteSandboxPlainText>());
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        return builder;
    }
}

/// <summary>Names the executor's connection in the host's start-up log when it is plain http (design 09, section 11; NFR-SEC-1).</summary>
internal sealed class RemoteSandboxPlainText(IOptions<RemoteSandboxOptions> options) : IPlainTextConnectionSource
{
    public IEnumerable<PlainTextConnection> PlainTextConnections() =>
        options.Value is { AllowPlainHttp: true, Url: { Scheme: "http" } url }
            ? [new PlainTextConnection("The remote sandbox executor", url.GetLeftPart(UriPartial.Authority), $"{RemoteSandboxOptions.SectionName}:AllowPlainHttp")]
            : [];
}
