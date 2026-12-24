using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Management;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>The start-up sweep of the in-process host (design 08, section 2; WP-3.6): ends with <c>host.lost</c> the runs that a stopped process
/// of the same host instance left in flight, which nothing else would end, since the in-process host does not resume a run. It runs only for an
/// instance that has a name of its own (<c>Prism:Agents:RunHost:InProcess:HostInstance</c>): a process that starts under that name is the one
/// that went, so its runs are known to be gone. Without a name every process is an instance of its own, and the runs of another live process
/// that shares the database are not touched. It finds the runs across tenants in the system scope of a background service, and ends each in its
/// tenant's own scope (TEN-14).</summary>
internal static class HostLostSweep
{
    /// <summary>The name of the background service in the audit record of its scope.</summary>
    public const string Service = "start-sweep";

    private const int Page = 200;

    /// <summary>Ends the runs in flight whose host reference is of the instance.</summary>
    /// <returns>The number of runs ended.</returns>
    public static async ValueTask<int> RunAsync(IServiceProvider services, string instance, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instance);
        var access = ManagementAccess.Of(services);
        var scope = await access.ForServiceAsync(Service, ct);
        var ender = new RunEnder(services.GetRequiredService<IRunStore>(), services.GetRequiredService<IStepJournal>(), services.GetRequiredService<TimeProvider>());
        var query = new ManagementRunQuery { InFlight = true, HostReferencePrefix = $"{InProcessRunHost.HostId}/{instance}/", Limit = Page };
        var seen = new HashSet<(Tenancy.TenantId, RunId)>();
        var ended = 0;
        while ((await access.ServiceReader.ListRunsAsync(scope, query, ct)).Items is { Count: > 0 } page && page.Select(r => seen.Add((r.Tenant, r.Id))).ToList().Contains(true))
        {
            foreach (var run in page)
            {
                await ender.EndAsync(run.Tenant, run.Id, RunBudget.Failed(RunEndReason.HostFailed, AgentErrorCodes.HostLost,
                    $"The process of the in-process host instance '{instance}' stopped while the run was in flight; the in-process host does not resume runs (design 08, section 2)."),
                    null, ct);
                ended++;
            }
        }

        return ended;
    }
}
