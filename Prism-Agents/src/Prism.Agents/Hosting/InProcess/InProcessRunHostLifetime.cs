using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>Ties the in-process host to the application's lifetime (design 08, section 2): on <c>ApplicationStopping</c> the host starts no
/// new step, and when the host's services stop it lets the steps in flight commit until the shutdown's deadline and ends the runs that cannot
/// continue with <c>host.lost</c>. Does nothing when the host registered another run host.</summary>
internal sealed class InProcessRunHostLifetime(IServiceProvider services) : IHostedService
{
    private CancellationTokenRegistration _stopping;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IRunHost>() is InProcessRunHost host && services.GetService<IHostApplicationLifetime>() is { } lifetime)
        {
            _stopping = lifetime.ApplicationStopping.Register(host.RequestStop);
        }

        if (services.GetService<IRunHost>() is InProcessRunHost && ApprovalRulesConfigured())
        {
            // The limit of the in-process host, stated where it matters (design 08, section 4.7; HIL-11).
            services.GetService<ILoggerFactory>()?.CreateLogger<InProcessRunHost>().LogWarning(
                "Approval rules are configured and the run host is the in-process host: a run that waits for an approval waits in this process's memory, and the request is lost if the process stops. Use a durable run host for approvals that must survive a restart.");
        }

        return Task.CompletedTask;
    }

    private bool ApprovalRulesConfigured()
    {
        if (services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Approvals.Rules.Count > 0)
        {
            return true;
        }

        try
        {
            return services.GetService<IAgentCatalog>() is Definition.AgentCatalog catalog
                && catalog.Registered.Any(a => a.Definition.Approvals.Rules.Count > 0 || a.Definition.Guardrails.Escalations.Count > 0);
        }
        catch (AgentConfigurationException)
        {
            // The start-up check reports a definition that is wrong.
            return false;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.DisposeAsync();
        if (services.GetService<IRunHost>() is InProcessRunHost host)
        {
            await host.ShutdownAsync(cancellationToken);
        }
    }
}
