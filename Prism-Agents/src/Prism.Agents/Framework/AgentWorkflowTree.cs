using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Framework;

/// <summary>One tree, and one budget, for the governed agents of a workflow of the framework (design 04, section 10.4; ORC-3, ORC-4). Prism-Agents
/// adds no orchestration engine: a <see cref="PrismAgent"/> goes into <c>AgentWorkflowBuilder.BuildSequential</c>, <c>BuildConcurrent</c> or a
/// graph of <c>WorkflowBuilder</c> as any agent does, and each of its turns is a run of its own, journalled and limited on its own. A tree is
/// what a workflow may add: a root run that stands for the workflow, under the workflow's name and with its limits, of which every governed run
/// started while the tree is entered (<see cref="Enter"/>) is a child. Each such run records the workflow as its parent, reserves from the
/// workflow's budget as a child reserves from its root's (WP-7.1), and is refused with the budget's reason when the workflow has nothing left.</summary>
/// <remarks>Disposing the tree ends its root, as completed, and cancels any of its runs still in flight. The tree's root is not hosted: it is a
/// budget and a parent, not a run that takes steps. While it runs it counts as one of the tenant's running root runs, and its runs, which are
/// children, count as none; its creation is not refused by the quota on concurrent runs.</remarks>
public sealed class AgentWorkflowTree : IAsyncDisposable
{
    private static readonly AsyncLocal<AgentWorkflowTree?> Ambient = new();
    private readonly IServiceProvider _services;
    private int _disposed;

    private AgentWorkflowTree(IServiceProvider services, TenantId tenant, RunId root, string workflow)
    {
        _services = services;
        Tenant = tenant;
        Root = root;
        Workflow = workflow;
    }

    /// <summary>The tree's tenant: the runs of another tenant do not join it.</summary>
    public TenantId Tenant { get; }

    /// <summary>The root run that stands for the workflow: the parent of every governed run of the workflow.</summary>
    public RunId Root { get; }

    /// <summary>The workflow's name, which is the root run's agent and the parent agent of each of its runs' events.</summary>
    public string Workflow { get; }

    /// <summary>The tree entered on the calling context, or null.</summary>
    internal static AgentWorkflowTree? Current => Ambient.Value;

    /// <summary>Creates the tree of a workflow: its root run, in the caller's tenant, with the workflow's limits as the one budget of its runs.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="workflow">The workflow's name.</param>
    /// <param name="limits">The workflow's limits: its budget for tokens, cost and active time, its <c>MaxAgents</c> and <c>MaxDepth</c>.</param>
    /// <param name="caller">The authenticated caller, from which the tenant is resolved, as for a run (TEN-2).</param>
    /// <param name="user">The end user the workflow acts for; each of its runs acts for the same user.</param>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The tree; enter it around the workflow's execution.</returns>
    /// <exception cref="RunRefusedException"><c>tenant.unresolved</c>.</exception>
    public static async ValueTask<AgentWorkflowTree> BeginAsync(IServiceProvider services, string workflow, RunLimits limits, ClaimsPrincipal? caller = null,
        RunPrincipal? user = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflow);
        ArgumentNullException.ThrowIfNull(limits);
        var tenant = await services.GetRequiredService<ITenantResolver>().ResolveAsync(new TenantResolutionContext(caller, services), ct)
            ?? throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved, "The tenant of the workflow could not be resolved."));
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var runs = services.GetRequiredService<IRunStore>();
        var now = time.GetUtcNow();
        var root = RunId.New(time);
        var admission = await runs.CreateAsync(tenant, new NewRun
        {
            Id = root,
            Session = SessionId.New(time),
            SessionDefaults = new NewSession { User = user?.Id, EntryAgent = workflow, CreatedAt = now },
            User = user?.Id,
            AgentName = workflow,
            AgentVersion = "workflow",
            ConfigHash = "workflow",
            Limits = limits,
            Mode = RunStartMode.Interactive,
            CreatedAt = now,
        }, ct);
        await runs.ProjectAsync(tenant, root, new RunProjection { Status = RunStatus.Running, Sequence = admission.Run!.ProjectedSequence + 1, At = now }, ct);
        return new AgentWorkflowTree(services, tenant, root, workflow);
    }

    /// <summary>Enters the tree on the calling context: every governed run that starts on it, and on the work it starts, such as the framework's
    /// execution of a workflow, joins the tree. Disposing the returned value leaves it.</summary>
    /// <returns>What leaves the tree.</returns>
    public IDisposable Enter()
    {
        var previous = Ambient.Value;
        Ambient.Value = this;
        return new Exit(previous);
    }

    /// <summary>Ends the tree's root, as completed, and cancels any of its runs still in flight.</summary>
    /// <returns>A task that completes when the root has ended.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var time = _services.GetService<TimeProvider>() ?? TimeProvider.System;
        await new RunEnder(_services.GetRequiredService<IRunStore>(), _services.GetRequiredService<IStepJournal>(), time)
            .EndAsync(Tenant, Root, new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed }, null, CancellationToken.None);
    }

    private sealed class Exit(AgentWorkflowTree? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
