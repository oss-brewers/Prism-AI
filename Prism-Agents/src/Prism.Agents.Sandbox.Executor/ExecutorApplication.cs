using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>Builds the executor application (design 10, section 9): its settings, validated at start; the container provider of its own
/// machine, unless a test gives another provider; the service, its gate, its metrics and its reaper; and its routes. Public so that the remote
/// provider's tests can run the service, as its own tests do; nothing else of the application is.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1515:Consider making public types internal",
    Justification = "The one entry of the application that the remote provider's tests use to run it; internals are visible to the application's own tests only.")]
public static class ExecutorApplication
{
    /// <summary>Builds the application.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="provider">The sandbox provider; the container provider, configured under <c>Prism:Agents:Sandbox:Container</c>, when null.</param>
    /// <param name="configure">Changes to the builder, applied last, such as a test's settings.</param>
    /// <returns>The application.</returns>
    public static WebApplication Create(string[] args, ISandboxProvider? provider = null, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var services = builder.Services;
        services.AddOptions<ExecutorOptions>().Bind(builder.Configuration.GetSection(ExecutorOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ExecutorOptions>, ExecutorOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddMetrics();
        if (provider is null)
        {
            new PrismAgentsBuilder(services).AddContainerSandbox(builder.Configuration);
        }
        else
        {
            services.AddSingleton(provider);
        }

        services.AddSingleton(sp =>
        {
            var o = sp.GetRequiredService<IOptions<ExecutorOptions>>().Value;
            return new FairGate(o.MaxConcurrentSandboxes, o.MaxQueue, o.QueueTimeout, sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton<ExecutorMetrics>();
        services.AddSingleton<ExecutorService>();
        services.AddHostedService<ExecutorSessionReaper>();
        services.AddOptions<KestrelServerOptions>().Configure<IOptions<ExecutorOptions>>((kestrel, o) =>
        {
            // The largest body is an execution whose files travel inline, in base64, or a file of a session.
            var limits = SandboxLimits.FromOptions(o.Value.Limits);
            kestrel.Limits.MaxRequestBodySize = Math.Max(limits.FileBytes, (limits.ExecutionFileBytes * 4 / 3) + (4 * 1024 * 1024));
        });
        configure?.Invoke(builder);
        var app = builder.Build();
        ExecutorEndpoints.Map(app);
        return app;
    }
}

/// <summary>Ends, every <see cref="ExecutorOptions.ReapInterval"/>, the sessions whose clients have gone away: those unused for their idle limit.</summary>
internal sealed class ExecutorSessionReaper(ExecutorService executor, IOptions<ExecutorOptions> options, TimeProvider time, ILogger<ExecutorSessionReaper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.ReapInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await executor.SweepAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning("The sweep of idle sessions failed, and runs again at the next interval: {Reason}", exception.Message);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
