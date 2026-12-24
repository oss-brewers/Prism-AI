using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Orchestration;

/// <summary>Starts and advances the child runs of a tree (design 04, section 10; WP-7.1), for the delegation of WP-7.2 and for any code that
/// runs inside a step of a run. A child is created with its lineage and its reservation from the tree's budget (<see cref="TreeBudget"/>), and
/// is advanced step by step inside its parent's step, through the parent's segment (<see cref="ChildRunSegment"/>), by the stepper the host
/// uses. A child whose parent is cancelled ends with <see cref="RunEndReason.Cancelled"/> before its parent does, so that a root never ends
/// while a child runs.</summary>
internal sealed class ChildRuns(IServiceProvider services)
{
    private IRunStore Runs => services.GetRequiredService<IRunStore>();

    private IStepJournal Journal => services.GetRequiredService<IStepJournal>();

    private TimeProvider Time => services.GetService<TimeProvider>() ?? TimeProvider.System;

    /// <summary>Starts the child of an agent that a parent's call asks for, or finds the one that the same call started before: its identifier
    /// is derived from the parent's run, step and call.</summary>
    /// <param name="tenant">The parent's tenant.</param>
    /// <param name="parent">The parent run.</param>
    /// <param name="step">The parent's step.</param>
    /// <param name="callId">The parent's call.</param>
    /// <param name="agent">The child's agent; its current version.</param>
    /// <param name="input">The child's input: the task, in a session of its own.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <returns>The child, or the refusal the parent's model reads.</returns>
    /// <exception cref="AgentException"><c>agent.unknown</c>.</exception>
    public async ValueTask<ChildStart> StartAsync(TenantId tenant, RunId parent, int step, string callId, string agent, IReadOnlyList<ChatMessage> input,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agent);
        ArgumentNullException.ThrowIfNull(input);
        var record = await Runs.GetAsync(tenant, parent, ct) ?? throw new InvalidOperationException($"The tenant '{tenant}' has no run '{parent}'.");
        var descriptor = await services.GetRequiredService<IAgentCatalog>().FindAsync(agent, null, tenant, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.AgentUnknown, $"No agent named '{agent}' is registered."));
        var id = RunLineage.ChildId(parent, step, callId);
        var now = Time.GetUtcNow();
        var child = new NewRun
        {
            Id = id,
            ParentCallId = callId,
            Session = SessionId.New(Time),
            SessionDefaults = new NewSession { EntryAgent = descriptor.Name, CreatedAt = now },
            AgentName = descriptor.Name,
            AgentVersion = descriptor.Version,
            ConfigHash = descriptor.ConfigHash,
            SettingsVersion = record.SettingsVersion,
            Limits = descriptor.Definition.Limits,
            Input = [.. input.Select((message, i) => NewMessage.From(message, now, id, step: null, ordinal: i))],
            CreatedAt = now,
        };
        return await new TreeBudget(Runs, Journal).StartChildAsync(record, child, descriptor.Definition.Limits, ct);
    }

    /// <summary>Advances a child to its end, or to a wait or a suspension, inside its parent's step: with the host's stepper, through the
    /// parent's segment. A child that was advanced before, in this process or another, goes on after its last committed step.</summary>
    /// <param name="child">The child's record.</param>
    /// <param name="parent">The segment of the parent's step.</param>
    /// <param name="ct">The parent's cancellation: when it is cancelled, the child ends with <see cref="RunEndReason.Cancelled"/>.</param>
    /// <returns>The child's last outcome: <see cref="StepOutcome.Finished"/>, or a wait, a suspension or a supersession for the caller.</returns>
    public async ValueTask<StepOutcome> RunAsync(RunRecord child, IRunSegment parent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(parent);
        if (child.ParentRun is null)
        {
            throw new ArgumentException($"The run '{child.Id}' is a root; only a child is advanced inside its parent's step.", nameof(child));
        }

        var segment = new ChildRunSegment(parent);
        var stepper = services.GetRequiredService<IRunStepper>();
        var cursor = new RunCursor(child.Id, child.Tenant, child.NextStep, RunCursor.CurrentFormatVersion);
        try
        {
            await BeginAsync(child, segment, ct);
            while (true)
            {
                var outcome = await stepper.AdvanceAsync(cursor, segment, ct);
                if (outcome is not StepOutcome.Continue next)
                {
                    return outcome;
                }

                cursor = next.Next;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelAsync(child, segment);
            throw;
        }
    }

    // A child that has not started is projected running, and its run.started is emitted, once: a child entered again after a crash is running.
    private async ValueTask BeginAsync(RunRecord child, ChildRunSegment segment, CancellationToken ct)
    {
        if (child.Status != RunStatus.Pending)
        {
            return;
        }

        var at = Time.GetUtcNow();
        if (await Runs.ProjectAsync(child.Tenant, child.Id, new RunProjection { Status = RunStatus.Running, Sequence = child.ProjectedSequence + 1, At = at }, ct))
        {
            var events = await RunEventWriter.ForAsync(segment, child, Runs, Time, ct);
            await segment.EmitAsync(new RunStartedEvent
            {
                Run = child.Id,
                RootRun = child.RootRun,
                ParentRun = child.ParentRun,
                ParentAgent = events.ParentAgent,
                ParentCallId = child.ParentCallId,
                Agent = events.Agent,
                At = at,
                AgentVersion = child.AgentVersion,
                Session = child.Session,
            }, ct);
        }
    }

    // The parent was cancelled: the child ends cancelled, with its last event, before the parent's end is written.
    private async ValueTask CancelAsync(RunRecord child, ChildRunSegment segment)
    {
        var record = await Runs.GetAsync(child.Tenant, child.Id, CancellationToken.None) ?? child;
        var events = await RunEventWriter.ForAsync(segment, record, Runs, Time, CancellationToken.None);
        await new RunEnder(Runs, Journal, Time).EndAsync(child.Tenant, child.Id, new RunCompletion
        {
            Status = RunStatus.Cancelled,
            Reason = RunEndReason.Cancelled,
            Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, $"The run '{child.ParentRun}' that started this run was cancelled."),
        }, events, CancellationToken.None);
    }
}
