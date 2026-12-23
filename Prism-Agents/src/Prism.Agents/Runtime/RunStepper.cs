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
/// <remarks>Not yet here: the limits of design 04, section 6 (steps, active time, loop detection; WP-1.7), the events of a step (WP-1.9), hooks
/// (WP-1.10), structured output, concurrency and cancellation (WP-1.11), and the tool pipeline of phase 2 behind the invoker.</remarks>
internal sealed class RunStepper(IServiceProvider services, IStepJournal journal, ISessionStore sessions, ITenantStore tenants, IAgentCatalog catalog,
    TimeProvider time) : IRunStepper
{
    /// <summary>Whether the step's model call is streamed: the path of <c>RunStreamingAsync</c>, whose deltas become events with WP-1.9.</summary>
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
            return new StepOutcome.Finished(Completion(run));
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

        // The version the run started with, every time it is entered; a run is never migrated (STA-16).
        var resolution = await new RunAgentResolver(catalog).ResolveAsync(run, ct);
        if (resolution.Agent is not { } agent)
        {
            return Failed(RunEndReason.AgentVersionUnavailable, resolution.Error!);
        }

        // The limits of design 04, section 6 are checked here, from the journal, before each step (WP-1.7).
        var step = view.Step;
        if (standing == StepStanding.Waiting)
        {
            step = await DecideAsync(run, cursor.Step, step!, segment.Answers, ct);
            if (StepReplayPlanner.Waiting(step).Count > 0)
            {
                return Wait(cursor, step);
            }
        }

        return await ExecuteAsync(cursor, segment, run, agent.Definition, step, ct);
    }

    private async ValueTask<StepOutcome> ExecuteAsync(RunCursor cursor, IRunSegment segment, RunRecord run, AgentDefinition agent, StepRecord? step,
        CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var loggers = services.GetService<ILoggerFactory>();
        var logger = loggers?.CreateLogger<RunStepper>() ?? (ILogger)NullLogger.Instance;
        var execution = new StepExecution(run, agent, cursor.Step, step, journal);
        var context = new RunModelContext(run.Tenant, run.Id, run.Session, run.User, agent, ModelBudget.For(run.Limits, run), time, agent.Parameters);
        context.BeginStep(cursor.Step, run.Limits.MaxActiveTime - run.ActiveTime);
        var recorder = new ToolInvocationRecorder(execution, time, logger);
        IReadOnlyList<ChatMessage> messages;
        try
        {
            var chain = new ModelChainFactory(services).Create(context, execution, f => f.FunctionInvoker = recorder.InvokeAsync);

            // A replayed step reaches no model, so the route is not resolved and no parameter is dropped for it.
            IReadOnlyList<ModelDescriptor> route = step is null
                ? await new StepModelClientFactory(services.GetRequiredService<IModelGateway>(), services.GetService<IModelCatalogue>()).ResolveAsync(context, ct)
                : [];
            var inner = InnerAgentFactory.Create(chain, agent, InnerAgentFactory.Options(agent, context.Parameters, route, logger), loggers, services);
            var session = await PrismAgentSession.Of(run).CreateInnerAsync(inner, sessions, ct);
            messages = Streaming ? await StreamAsync(inner, session, ct) : (await inner.RunAsync(session, null, ct)).Messages.ToList();
        }
        catch (Exception) when (execution.IsSuperseded)
        {
            return new StepOutcome.Superseded(cursor);
        }
        catch (Exception e) when (!execution.Faulted && ModelErrorMapper.Map(e, context.ActiveTimeEnded()) is { } failure)
        {
            // A failed model call ends the run with its reason; the host's projection writes the end, since the step has nothing to commit.
            // gateway.unavailable ends nothing: the step fails as a failure of the host, which repeats it (design 05, section 5.1).
            return failure.EndReason is { } reason ? Failed(reason, failure.Error) : throw new AgentException(failure.Error, e);
        }

        execution.ThrowIfFaulted();
        if (execution.Waits)
        {
            // Nothing of the step executed: its messages are discarded and nothing is committed (design 04, section 5.5).
            return Wait(cursor, execution.Step!);
        }

        return await new StepCommitter(journal, time).CommitAsync(cursor, segment, execution, messages, started, ct);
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
    private async ValueTask<StepRecord> DecideAsync(RunRecord run, int index, StepRecord step, IReadOnlyList<RequestAnswer> answers, CancellationToken ct)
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
        return (await journal.ReadAsync(run.Tenant, run.Id, index, ct)).Step ?? step;
    }

    private static StepOutcome.Wait Wait(RunCursor cursor, StepRecord step) =>
        new(cursor, [.. StepReplayPlanner.Waiting(step).Select(c => new PendingRequest(StepCallScreener.RequestId(cursor.Run, cursor.Step, c.CallId), PendingRequestKind.Approval)
        {
            Step = cursor.Step,
            CallId = c.CallId,
            Tool = c.Tool,
        })]);

    private static StepOutcome.Finished Failed(RunEndReason reason, AgentError error) => new(new RunCompletion { Status = RunStatus.Failed, Reason = reason, Error = error });

    // A run that has ended cannot be advanced: its step reports how it ended, as its record keeps it.
    private static RunCompletion Completion(RunRecord run) => new()
    {
        Status = run.Status,
        Reason = run.EndReason ?? run.Status switch
        {
            RunStatus.Completed => RunEndReason.Completed,
            RunStatus.Cancelled => RunEndReason.Cancelled,
            _ => RunEndReason.HostFailed,
        },
        Output = run.Output,
        StructuredOutput = run.StructuredOutput,
        Error = run.Error,
    };
}
