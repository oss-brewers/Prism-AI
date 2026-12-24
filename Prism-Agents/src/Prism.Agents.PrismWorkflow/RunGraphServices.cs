using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Workflows.Api;

namespace Prism.Agents.PrismWorkflow;

/// <summary>What the executors of the run graph reach in the process that claimed the run: the engine's stepper and its seam for an end, the
/// run store and the journal for what an approver is shown, Prism AI Workflow's control, the operator's suspensions and the cursor's format.
/// Prism AI Workflow builds the graph again on every claim, so the executors keep nothing of their own.</summary>
internal sealed class RunGraphServices(IRunStepper stepper, IRunEndWriter ends, IRunStore runs, IStepJournal journal, IInstanceControl control,
    SuspendRequests suspensions, RunCursorFormat cursors, IOptions<PrismWorkflowRunHostOptions> options, IOptions<PrismAgentsOptions> agents, TimeProvider time,
    ILoggerFactory? loggers = null, Audit.IAuditWriter? audit = null)
{
    public IRunStepper Stepper { get; } = stepper;

    public IRunEndWriter Ends { get; } = ends;

    public IRunStore Runs { get; } = runs;

    public IStepJournal Journal { get; } = journal;

    public IInstanceControl Control { get; } = control;

    public SuspendRequests Suspensions { get; } = suspensions;

    public RunCursorFormat Cursors { get; } = cursors;

    public TimeProvider Time { get; } = time;

    /// <summary>The one audit trail, for what the turn audits itself: an approval it raises (WP-4.7).</summary>
    public Audit.IAuditWriter? Audit { get; } = audit;

    public string HostInstance { get; } = HostInstanceOf(options.Value);

    /// <summary>The expiry of an approval whose request carries no terms of its own.</summary>
    public TimeSpan DefaultExpiry { get; } = agents.Value.Approvals.DefaultExpiry;

    public ILogger Logger { get; } = loggers?.CreateLogger("Prism.Agents.PrismWorkflow.AgentRunWorkflow") ?? NullLogger.Instance;

    public static string HostInstanceOf(PrismWorkflowRunHostOptions options) =>
        options.HostInstance ?? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Environment.MachineName}:{Environment.ProcessId}");
}
