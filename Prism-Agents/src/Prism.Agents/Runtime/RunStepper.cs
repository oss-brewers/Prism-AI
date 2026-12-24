using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Advances a run by exactly one step (design 04, section 5; design 08, section 1; AGT-2, STA-4, STA-13, STA-14, STO-5). A step is one
/// call of the framework's <see cref="ChatClientAgent"/>, over the model chain of WP-1.4 and the session's history: the model is called once
/// unless the journal holds the step's response, the response is recorded with its screened calls before any of them executes (T1), each call
/// is replayed or executed through the step's invoker (T3, T4), and the step is committed conditionally on the run's next step (T5). The
/// stepper holds no state between two calls: a new instance, on any process, continues where another stopped, and a step entered again is a
/// continuation of the step, never a repeat of what it recorded (design 04, section 5.4).</summary>
/// <remarks>Before each step the limits of design 04, section 6 are checked from the run's record and its history (<see cref="RunBudget"/>,
/// <see cref="LoopDetector"/>), and the step's cancellation is set to the active time that remains; every end goes through
/// <see cref="RunEnder"/>. The step emits its events through <see cref="IRunSegment.EmitAsync"/> (WP-1.9). Not yet here: hooks (WP-1.10),
/// structured output, concurrency and the mapping of a cancellation (WP-1.11), and the tool pipeline of phase 2 behind the invoker.</remarks>
internal sealed class RunStepper(IServiceProvider services, IStepJournal journal, ISessionStore sessions, ITenantStore tenants, IAgentCatalog catalog,
    TimeProvider time) : IRunStepper
{
    /// <summary>Whether the step's model call is streamed, where every model of its route can stream: the path whose deltas reach the caller as
    /// events (design 04, section 7.2). The stepper the container holds streams.</summary>
    internal bool Streaming { get; init; }

    public async ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentOutOfRangeException.ThrowIfNegative(cursor.Step);
        if (cursor.FormatVersion is < 1 or > RunCursor.CurrentFormatVersion)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.CheckpointUnsupported,
                $"The cursor's format {cursor.FormatVersion} is not one this release reads (1 to {RunCursor.CurrentFormatVersion})."));
        }

        // 1. Read the journal view of the step, with the run's counters (design 04, section 5.3).
        var view = await journal.ReadAsync(cursor.Tenant, cursor.Run, cursor.Step, ct);
        var run = view.Run ?? throw new InvalidOperationException($"The tenant '{cursor.Tenant}' has no run '{cursor.Run}'.");
        if (run.IsTerminal)
        {
            // A run that has ended cannot be advanced: its step reports how it ended, as its record keeps it, and emits nothing.
            return new StepOutcome.Finished(RunEnder.Completion(run));
        }

        var standing = StepReplayPlanner.Enter(run, cursor.Step, view.Step);
        if (standing == StepStanding.Committed)
        {
            return new StepOutcome.Continue(cursor.Next());
        }

        if (cursor.Step > run.NextStep)
        {
            throw new InvalidOperationException($"The run '{run.Id}' is at step {run.NextStep}; the cursor's step {cursor.Step} is out of sequence.");
        }

        if (await tenants.GetAsync(run.Tenant, ct) is { Status: not TenantStatus.Active })
        {
            return new StepOutcome.Suspend(cursor, AgentErrorCodes.TenantSuspended);
        }

        var events = new RunEventWriter(segment, run, time);
        var ender = new RunEnder(services.GetRequiredService<IRunStore>(), journal, time);

        // The version the run started with, every time it is entered; a run is never migrated (STA-16).
        var resolution = await new RunAgentResolver(catalog).ResolveAsync(run, ct);
        if (resolution.Agent is not { } agent)
        {
            return await ender.EndAsync(run.Tenant, run.Id, new RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.AgentVersionUnavailable, Error = resolution.Error }, events, ct);
        }

        // 2. The limits (design 04, section 6), from the committed totals and the history, before anything of the step is written or run.
        if (RunBudget.Of(run).Exhausted() is { } exhausted)
        {
            return await ender.EndAsync(run.Tenant, run.Id, exhausted, events, ct);
        }

        var history = await PrismAgentSession.Of(run).ReadStoredAsync(sessions, ct);
        if (LoopDetector.Check(history, run.Id, run.Limits.RepeatedCallLimit) is { } loop)
        {
            return await ender.EndAsync(run.Tenant, run.Id, loop, events, ct);
        }

        var step = view.Step;
        var decided = new HashSet<string>(StringComparer.Ordinal);
        if (standing == StepStanding.Waiting)
        {
            step = await DecideAsync(run, cursor.Step, step!, segment.Answers, decided, ct);
            if (StepReplayPlanner.Waiting(step).Count > 0)
            {
                return Wait(cursor, step);
            }
        }
        else if (standing == StepStanding.Fresh)
        {
            await events.StepStartedAsync(cursor.Step, ct);
        }

        return await ExecuteAsync(cursor, segment, run, agent.Definition, step, history, events, ender, decided, ct);
    }

    private async ValueTask<StepOutcome> ExecuteAsync(RunCursor cursor, IRunSegment segment, RunRecord run, AgentDefinition agent, StepRecord? step,
        IReadOnlyList<StoredMessage> history, RunEventWriter events, RunEnder ender, ISet<string> decided, CancellationToken ct)
    {
        var clock = ActiveTimeClock.Start(time);
        if (step is not null)
        {
            // The model call of a step recorded by an earlier segment, such as one that waited for a decision, is active time of the step.
            clock.Carry(step.Response.StartedAt, step.Response.RespondedAt);
        }

        // The step's cancellation is set to the active time the run has left (design 04, section 6): a limit reached mid-step cancels the step,
        // what it recorded stays in the journal, and the run ends with the reason.
        var remaining = RunBudget.Of(run).RemainingActiveTime - clock.Carried;
        using var limit = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var token = linked.Token;
        var loggers = services.GetService<ILoggerFactory>();
        var logger = loggers?.CreateLogger<RunStepper>() ?? (ILogger)NullLogger.Instance;
        var execution = new StepExecution(run, agent, cursor.Step, step, journal, services) { Events = events };
        foreach (var call in decided)
        {
            execution.DecidedHere.Add(call);
        }

        var context = new RunModelContext(run.Tenant, run.Id, run.Session, run.User, agent, ModelBudget.For(run.Limits, run), time, agent.Parameters);
        context.BeginStep(cursor.Step, remaining);
        var recorder = new ToolInvocationRecorder(execution, time, logger);
        IReadOnlyList<ChatMessage> messages;
        try
        {
            var chain = new ModelChainFactory(services).Create(context, execution, f => f.FunctionInvoker = recorder.InvokeAsync);

            // A replayed step reaches no model, so the route is not resolved and no parameter is dropped for it.
            IReadOnlyList<ModelDescriptor> route = step is null
                ? await new StepModelClientFactory(services.GetRequiredService<IModelGateway>(), services.GetService<IModelCatalogue>()).ResolveAsync(context, token)
                : [];
            var streaming = Streaming && route.All(m => m.Has(ModelCapabilities.Streaming));
            if (streaming)
            {
                context.OnUpdate = (update, c) => events.DeltaAsync(cursor.Step, update, c);
            }

            var inner = InnerAgentFactory.Create(chain, agent, InnerAgentFactory.Options(agent, context.Parameters, route, logger), loggers, services);
            var session = await PrismAgentSession.CreateInnerAsync(inner, history, token);
            messages = streaming ? await StreamAsync(inner, session, token) : (await inner.RunAsync(session, null, token)).Messages.ToList();
        }
        catch (Exception) when (execution.IsSuperseded)
        {
            return new StepOutcome.Superseded(cursor);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested && !execution.Faulted)
        {
            return await ender.EndAsync(run.Tenant, run.Id, RunBudget.Failed(RunEndReason.TimeLimit, AgentErrorCodes.RunTimeLimit,
                $"The run's active time of {run.Limits.MaxActiveTime:c} (MaxActiveTime) ended during step {cursor.Step}."), events, ct);
        }
        catch (Exception e) when (!execution.Faulted && ModelErrorMapper.Map(e, context.ActiveTimeEnded()) is { } failure)
        {
            // A failed model call ends the run with its reason. gateway.unavailable ends nothing: the step fails as a failure of the host, which
            // repeats it (design 05, section 5.1).
            return failure.EndReason is { } reason
                ? await ender.EndAsync(run.Tenant, run.Id, new RunCompletion { Status = RunStatus.Failed, Reason = reason, Error = failure.Error }, events, ct)
                : throw new AgentException(failure.Error, e);
        }

        execution.ThrowIfFaulted();
        if (execution.Ending is { } ending && !execution.EndingCommits)
        {
            // The step ended the run with calls that did not run: it is not committed, and what it recorded stays in the journal.
            return await ender.EndAsync(run.Tenant, run.Id, ending, events, ct);
        }

        if (execution.Waits)
        {
            // Nothing of the step executed: its messages are discarded and nothing is committed (design 04, section 5.5).
            return Wait(cursor, execution.Step!);
        }

        return await new StepCommitter(journal, ender, time).CommitAsync(cursor, segment, execution, messages, clock, ct);
    }

    private static async ValueTask<List<ChatMessage>> StreamAsync(ChatClientAgent agent, AgentSession session, CancellationToken ct)
    {
        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync(session, null, ct))
        {
            updates.Add(update);
        }

        return [.. updates.ToAgentResponse().Messages];
    }

    // T2: the decisions that the segment's answers carry for the calls that wait. A call that has a decision keeps its first.
    private async ValueTask<StepRecord> DecideAsync(RunRecord run, int index, StepRecord step, IReadOnlyList<RequestAnswer> answers, HashSet<string> decided,
        CancellationToken ct)
    {
        var decisions = new List<ToolCallDecision>();
        foreach (var call in StepReplayPlanner.Waiting(step))
        {
            var requestId = StepCallScreener.RequestId(run.Id, index, call.CallId);
            if (answers.FirstOrDefault(a => string.Equals(a.RequestId, requestId, StringComparison.Ordinal) && a.Approval is not null) is not { Approval: { } outcome } answer)
            {
                continue;
            }

            decisions.Add(new ToolCallDecision
            {
                CallId = call.CallId,
                Decision = outcome.Decision switch
                {
                    ApprovalDecision.Approved => ToolDecisionKind.Approved,
                    ApprovalDecision.Expired => ToolDecisionKind.Expired,
                    _ => ToolDecisionKind.Rejected,
                },
                DecidedBy = outcome.DecidedBy,
                EffectiveArguments = outcome.Decision == ApprovalDecision.Approved ? outcome.EditedArguments : null,
                At = answer.AnsweredAt,
            });
        }

        if (decisions.Count == 0)
        {
            return step;
        }

        await journal.RecordDecisionsAsync(run.Tenant, run.Id, index, decisions, ct);
        foreach (var decision in decisions)
        {
            decided.Add(decision.CallId);
        }

        return (await journal.ReadAsync(run.Tenant, run.Id, index, ct)).Step ?? step;
    }

    private static StepOutcome.Wait Wait(RunCursor cursor, StepRecord step) =>
        new(cursor, [.. StepReplayPlanner.Waiting(step).Select(c => new PendingRequest(StepCallScreener.RequestId(cursor.Run, cursor.Step, c.CallId), PendingRequestKind.Approval)
        {
            Step = cursor.Step,
            CallId = c.CallId,
            Tool = c.Tool,
        })]);
}
