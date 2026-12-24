using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using HealthReport = PrismRag.Abstractions.Operations.HealthReport;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// Runs before the host reports ready. It resolves every selected infrastructure provider once, so that a
/// provider that cannot be created fails the start and not the first request, and it runs the health checks
/// of the plugins. An unhealthy plugin that serves a selected infrastructure port stops the host; any other
/// unhealthy plugin is recorded and logged.
/// </summary>
public sealed partial class PluginStartupValidator(
    IServiceProvider services,
    PluginRegistry registry,
    PortSelectionOptions selection,
    TimeProvider timeProvider,
    ILogger<PluginStartupValidator> logger) : IHostedLifecycleService
{
    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => ValidateAsync(cancellationToken);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Resolves the selected providers and runs the health checks.</summary>
    /// <exception cref="PluginLoadException">
    /// A required port has no provider, a selected provider cannot be created, or a plugin that serves a
    /// selected infrastructure port is unhealthy.
    /// </exception>
    public async Task ValidateAsync(CancellationToken cancellationToken)
    {
        var essential = ResolveSelectedProviders();
        var failures = new List<string>();

        foreach (var check in registry.HealthChecks)
        {
            var report = await RunAsync(check, cancellationToken).ConfigureAwait(false);
            registry.ReportHealth(check.PluginId, report, timeProvider.GetUtcNow());

            if (report.State == HealthState.Healthy)
            {
                continue;
            }

            LogUnhealthy(logger, check.PluginId, check.Name, report.State, report.Description);
            if (report.State == HealthState.Unhealthy && essential.Contains(check.PluginId))
            {
                failures.Add($"'{check.PluginId}' ({check.Name}): {report.Description}");
            }
        }

        if (failures.Count > 0)
        {
            throw new PluginLoadException($"A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. {string.Join(" ", failures)}");
        }

        var enabledCount = registry.Plugins.Count(plugin => plugin.Status == PluginStatus.Enabled);
        var checkCount = registry.HealthChecks.Count;
        LogValidated(logger, enabledCount, checkCount);
    }

    /// <summary>Resolves each selected provider once and returns the ids of the plugins that serve them.</summary>
    private HashSet<string> ResolveSelectedProviders()
    {
        var essential = new HashSet<string>(StringComparer.Ordinal);

        foreach (var port in PortId.Infrastructure)
        {
            var key = selection.ProviderFor(port);
            if (key is null)
            {
                if (PortSelectionOptions.IsRequired(port))
                {
                    throw PortErrors.NotSelected(port, registry);
                }

                continue;
            }

            var registration = registry.FindProvider(port, key) ?? throw PortErrors.NotRegistered(port, key, registry);

            try
            {
                services.GetRequiredKeyedService(registration.ServiceType ?? InfrastructurePorts.ServiceType(port), key);
            }
            catch (InvalidOperationException exception)
            {
                throw new PluginLoadException(
                    $"The {port} provider '{key}' of the plugin '{registration.PluginId}' could not be created: {exception.Message}", exception)
                {
                    PluginId = registration.PluginId,
                    Setting = PortSelectionOptions.SettingPath(port),
                };
            }

            essential.Add(registration.PluginId);
        }

        return essential;
    }

    private async Task<HealthReport> RunAsync(PluginHealthCheck check, CancellationToken cancellationToken)
    {
        try
        {
            var instance = (IHealthCheck)services.GetRequiredService(check.CheckType);
            var context = new HealthCheckContext
            {
                Registration = new HealthCheckRegistration(check.Name, instance, failureStatus: HealthStatus.Unhealthy, tags: null),
            };

            var result = await instance.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false);
            return result.Status switch
            {
                HealthStatus.Healthy => HealthReport.Healthy,
                HealthStatus.Degraded => HealthReport.Degraded(result.Description ?? "The health check reported a degraded service."),
                _ => HealthReport.Unhealthy(result.Description ?? result.Exception?.Message ?? "The health check failed."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A health check that throws is a health check that failed; what it threw is the description.
            return HealthReport.Unhealthy($"The health check threw {exception.GetType().Name}: {exception.Message}");
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Plugin {PluginId} health check {CheckName} is {State}: {Description}")]
    private static partial void LogUnhealthy(ILogger logger, string pluginId, string checkName, HealthState state, string? description);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Plugins validated: {EnabledCount} enabled, {CheckCount} health checks run")]
    private static partial void LogValidated(ILogger logger, int enabledCount, int checkCount);
}
