using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;

namespace Prism.Agents.Diagnostics;

/// <summary>Adds Prism-Agents' health checks to the host's (design 11, section 7; OBS-7; WP-8.2).</summary>
public static class PrismAgentsHealthCheckExtensions
{
    /// <summary>The time limit of each check unless one is given: the stores must answer within two seconds (design 11, section 7).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Adds the checks, each with a time limit: <c>prism-agents-live</c> (tagged <c>live</c>), the stores <c>prism-agents-stores</c>,
    /// the run host <c>prism-agents-run-host</c> and the tenant deletions <c>prism-agents-tenant-deletions</c> (tagged <c>ready</c>; degraded, never
    /// unhealthy, when the last retention pass of this process found a deletion past its deadline), the sandbox providers <c>prism-agents-sandbox</c> (tagged
    /// <c>optional</c>, degraded at worst), and every <see cref="IComponentHealthCheck"/> that a component registered, such as the PostgreSQL
    /// stores' check of the database and its schema. Prism Gateway's checks of its store and connections are the gateway's own
    /// (<c>AddPrismGatewayStore</c>, <c>AddPrismGatewayConnection</c>).</summary>
    /// <param name="builder">The host's health checks.</param>
    /// <param name="timeout">The time limit of each check; two seconds when null.</param>
    /// <returns>The builder.</returns>
    public static IHealthChecksBuilder AddPrismAgentsHealthChecks(this IHealthChecksBuilder builder, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var limit = timeout ?? DefaultTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(timeout));
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, LivenessCheck>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, StoresHealthCheck>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, RunHostHealthCheck>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, SandboxHealthCheck>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IComponentHealthCheck, TenantDeletionsHealthCheck>());
        builder.Services.AddSingleton<IConfigureOptions<HealthCheckServiceOptions>>(sp => new Registrar(sp, limit));
        return builder;
    }

    // Adds a registration for each component's check by its name; a component's check replaces the engine's of the same name.
    private sealed class Registrar(IServiceProvider services, TimeSpan timeout) : IConfigureOptions<HealthCheckServiceOptions>
    {
        public void Configure(HealthCheckServiceOptions options)
        {
            var checks = services.GetServices<IComponentHealthCheck>().ToList();
            foreach (var group in checks.GroupBy(c => c.Name, StringComparer.Ordinal))
            {
                var check = group.FirstOrDefault(c => c is not IEngineHealthCheck) ?? group.First();
                if (options.Registrations.Any(r => string.Equals(r.Name, check.Name, StringComparison.Ordinal)))
                {
                    continue;
                }

                var tags = check is LivenessCheck ? new[] { PrismAgentsHealthTags.Live } : [check.Required ? PrismAgentsHealthTags.Ready : PrismAgentsHealthTags.Optional];
                options.Registrations.Add(new HealthCheckRegistration(check.Name, _ => new Bounded(check), check.Required ? HealthStatus.Unhealthy : HealthStatus.Degraded,
                    tags, timeout));
            }
        }
    }

    // The rules of every check (WP-8.2): an optional check is never worse than degraded, and a check that throws or times out reports its kind of
    // failure only, never the exception's message or data, which can hold a connection string.
    private sealed class Bounded(IComponentHealthCheck check) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            HealthCheckResult result;
            try
            {
                result = await check.CheckHealthAsync(context, cancellationToken);
                result = new HealthCheckResult(result.Status, result.Description);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = new HealthCheckResult(context.Registration.FailureStatus, $"The check {check.Name} did not answer within its time limit.");
            }
            catch (Exception e)
            {
                result = new HealthCheckResult(context.Registration.FailureStatus, $"The check {check.Name} failed ({e.GetType().Name}).");
            }

            return !check.Required && result.Status == HealthStatus.Unhealthy ? new HealthCheckResult(HealthStatus.Degraded, result.Description) : result;
        }
    }
}

/// <summary>A check of the engine's own, which a component's check of the same name replaces.</summary>
internal interface IEngineHealthCheck : IComponentHealthCheck;

/// <summary><c>prism-agents-live</c>: the process runs. It depends on nothing, so that liveness never fails for an outage elsewhere.</summary>
internal sealed class LivenessCheck : IEngineHealthCheck
{
    public string Name => "prism-agents-live";

    public bool Required => true;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy("The process runs."));
}

/// <summary><c>prism-agents-stores</c> of stores that keep their data in the process: they cannot be down. A store with a database registers a
/// check of the same name that queries it (the PostgreSQL stores do).</summary>
internal sealed class StoresHealthCheck(IRunStore runs) : IEngineHealthCheck
{
    public string Name => "prism-agents-stores";

    public bool Required => true;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy($"The stores are {runs.Descriptor.Id}, in the process."));
}

/// <summary><c>prism-agents-run-host</c>: a run host is registered and takes runs. A durable host registers its own check, of its stores and its
/// dispatcher, under this name.</summary>
internal sealed class RunHostHealthCheck(IServiceProvider services) : IEngineHealthCheck
{
    public string Name => "prism-agents-run-host";

    public bool Required => true;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(services.GetService<IRunHost>() is { } host
            ? HealthCheckResult.Healthy($"The run host '{host.Descriptor.Id}' takes runs.")
            : HealthCheckResult.Unhealthy("No run host is registered."));
}

/// <summary><c>prism-agents-sandbox</c>: each sandbox provider's own probe. A provider that cannot acquire a sandbox makes the code tools
/// unavailable and nothing else, so the check is degraded at worst.</summary>
internal sealed class SandboxHealthCheck(IEnumerable<ISandboxProvider> providers) : IEngineHealthCheck
{
    public string Name => "prism-agents-sandbox";

    public bool Required => false;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var down = new List<string>();
        var count = 0;
        foreach (var provider in providers)
        {
            count++;
            if (!(await provider.CheckHealthAsync(cancellationToken)).Healthy)
            {
                down.Add(provider.Descriptor.Id);
            }
        }

        return count == 0 ? HealthCheckResult.Healthy("No sandbox provider is registered.")
            : down.Count == 0 ? HealthCheckResult.Healthy($"{count} sandbox provider(s) can acquire a sandbox.")
            : HealthCheckResult.Degraded($"The sandbox provider(s) {string.Join(", ", down)} cannot acquire a sandbox: code tools are unavailable.");
    }
}

/// <summary><c>prism-agents-tenant-deletions</c> (design 02, section 10; WP-3.10's hand-off): degraded while the last retention pass of this process
/// found a tenant deletion past its deadline, which the pass also logs as an error. It reads what the pass recorded, never the stores, so it
/// reads no tenant's data; a process that runs no retention pass reports healthy. It never reports unhealthy: an overdue deletion must not take
/// an instance out of rotation.</summary>
internal sealed class TenantDeletionsHealthCheck : IEngineHealthCheck
{
    private (int Overdue, DateTimeOffset At)? _last;

    public string Name => "prism-agents-tenant-deletions";

    public bool Required => true;

    /// <summary>Records what a retention pass found.</summary>
    public void Record(int overdue, DateTimeOffset at) => _last = (overdue, at);

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) => Task.FromResult(_last switch
    {
        null => HealthCheckResult.Healthy("No retention pass has run in this process."),
        { Overdue: 0 } last => HealthCheckResult.Healthy($"No tenant deletion was past its deadline at the retention pass of {last.At:O}."),
        { } last => HealthCheckResult.Degraded($"{last.Overdue} tenant deletion(s) were past their deadline at the retention pass of {last.At:O}."),
    });
}
