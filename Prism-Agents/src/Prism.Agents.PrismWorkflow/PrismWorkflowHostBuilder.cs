using Microsoft.Extensions.DependencyInjection;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>How a host composes the Prism AI Workflow run host (design 08, section 3.1): what it registers on Prism AI Workflow itself, such as
/// its stores and messaging, which are registered before anything else so that Prism AI Workflow's defaults leave them in place; the settings of
/// Prism AI Workflow; and the roles of this process.</summary>
public sealed class PrismWorkflowHostBuilder
{
    private readonly List<Action<IServiceCollection>> _services = [];
    private readonly List<Action<WorkflowHostOptions>> _workflow = [];

    internal PrismWorkflowHostBuilder()
    {
    }

    /// <summary>The roles of this process; <see cref="RunHostRole.All"/> unless set.</summary>
    public RunHostRole Role { get; private set; } = RunHostRole.All;

    internal IReadOnlyList<Action<IServiceCollection>> Services => _services;

    internal IReadOnlyList<Action<WorkflowHostOptions>> Workflow => _workflow;

    /// <summary>Registers what the host wants on Prism AI Workflow itself, such as <c>AddPostgreSqlStores</c> and <c>AddPostgreSqlMessaging</c>.
    /// Run before Prism AI Workflow registers its defaults, so that these registrations win.</summary>
    /// <param name="configure">The registrations.</param>
    /// <returns>This builder.</returns>
    public PrismWorkflowHostBuilder ConfigureServices(Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _services.Add(configure);
        return this;
    }

    /// <summary>Changes Prism AI Workflow's own settings (its leases, retries and drain), after those it binds from <c>Prism:Workflow</c>.</summary>
    /// <param name="configure">The change.</param>
    /// <returns>This builder.</returns>
    public PrismWorkflowHostBuilder ConfigureWorkflow(Action<WorkflowHostOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _workflow.Add(configure);
        return this;
    }

    /// <summary>Sets what this process runs: <see cref="RunHostRole.Worker"/> executes runs (Prism AI Workflow's dispatcher, its drain and its
    /// approval expiry, and the projection), <see cref="RunHostRole.Starter"/> starts and controls them, and <see cref="RunHostRole.All"/> both.</summary>
    /// <param name="role">The roles.</param>
    /// <returns>This builder.</returns>
    public PrismWorkflowHostBuilder RunBackgroundServices(RunHostRole role)
    {
        if (role == 0 || (role & ~RunHostRole.All) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "A process is a Starter, a Worker, or both.");
        }

        Role = role;
        return this;
    }
}
