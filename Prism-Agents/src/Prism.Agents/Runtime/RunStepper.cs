using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Contexts;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Sessions;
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

        // The step's span, beneath its segment's, its logging scope and its metrics (design 11, sections 2 to 4; WP-8.1).
        var telemetry = new Diagnostics.StepTelemetry(services, segment, cursor, time);
        try
        {
            var outcome = await AdvanceCoreAsync(cursor, segment, telemetry, ct);
            telemetry.Complete(outcome);
            return outcome;
        }
        catch (Exception exception)
        {
            telemetry.Fail(exception);
            throw;
        }
    }

    private async ValueTask<StepOutcome> AdvanceCoreAsync(RunCursor cursor, IRunSegment segment, Diagnostics.StepTelemetry telemetry, CancellationToken ct)
    {
        if (cursor.FormatVersion is < 1 or > RunCursor.CurrentFormatVersion)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.CheckpointUnsupported,
                $"The cursor's format {cursor.FormatVersion} is not one this release reads (1 to {RunCursor.CurrentFormatVersion})."));
        }

        // A cancelled run takes no further step: nothing is read, written or called (design 04, sections 5.3 and 9.4; WP-1.11).
        ct.ThrowIfCancellationRequested();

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
            // A cursor ahead of the journal is a corrupt or tampered checkpoint (design 08, section 3.4; T12): refused once, as itself, not retried
            // by a host as a failure of its own (WP-9.4, finding R-8).
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.CheckpointCorrupt,
                $"The run '{run.Id}' is at step {run.NextStep}; the cursor's step {cursor.Step} is out of sequence."));
        }

        telemetry.Begin(run, resumed: cursor.Step > 0 || view.Step is not null, replayed: view.Step is not null);
        await telemetry.ReadCaptureAsync(ct);

        if (await tenants.GetAsync(run.Tenant, ct) is { Status: not TenantStatus.Active })
        {
            return new StepOutcome.Suspend(cursor, AgentErrorCodes.TenantSuspended);
        }

        var runStore = services.GetRequiredService<IRunStore>();
        var events = await RunEventWriter.ForAsync(segment, run, runStore, time, ct);
        var ender = new RunEnder(runStore, journal, time) { Services = services };

        // The version the run started with, every time it is entered; a run is never migrated (STA-16).
        var resolution = await new RunAgentResolver(catalog).ResolveAsync(run, ct);
        if (resolution.Agent is not { } agent)
        {
            return await ender.EndAsync(run.Tenant, run.Id, new RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.AgentVersionUnavailable, Error = resolution.Error }, events, ct);
        }

        // The after-run hooks observe a run that ends without an answer (design 04, section 8; WP-1.10).
        if (Hooks.HookPipeline.For(agent.Definition, services) is { HasRunHooks: true } runHooks)
        {
            ender.Observe = (record, completion, c) => RunHooks.ObserveAsync(runHooks, record, agent.Definition, completion, services, journal, c);
        }

        // 2. The limits (design 04, section 6), from the committed totals and the history, before anything of the step is written or run.
        // A run of a tree counts what its children hold as spent (ORC-4; WP-7.1); a root that has started no child reads only its record.
        var budget = await new Orchestration.TreeBudget(runStore, journal).BudgetAsync(run, ct);
        if (budget.Exhausted() is { } exhausted)
        {
            return await ender.EndAsync(run.Tenant, run.Id, exhausted, events, ct);
        }

        var history = await PrismAgentSession.Of(run).ReadStoredAsync(sessions, ct);
        if ((LoopDetector.Check(history, run.Id, run.Limits.RepeatedCallLimit) ?? Orchestration.HandoffLoop.Check(history, run.Id, run.Limits.RepeatedCallLimit)) is { } loop)
        {
            return await ender.EndAsync(run.Tenant, run.Id, loop, events, ct);
        }

        var step = view.Step;
        var decided = new HashSet<string>(StringComparer.Ordinal);
        if (standing == StepStanding.Waiting)
        {
            step = await DecideAsync(run, cursor.Step, step!, segment.Answers, decided, ct);
            if (StepReplayPlanner.Waiting(step).Count > 0 && ExpiredToEnd(step) is null)
            {
                return Wait(cursor, step);
            }
        }
        else if (standing == StepStanding.Fresh)
        {
            await events.StepStartedAsync(cursor.Step, ct);
        }

        // An approval that expired under ApprovalExpiryAction.EndRun ends the run, and no call of the step runs (design 08, sections 4.2 and 4.4).
        if (step is not null && ExpiredToEnd(step) is { } expired)
        {
            return await ender.EndAsync(run.Tenant, run.Id, RunBudget.Failed(RunEndReason.ApprovalExpired, AgentErrorCodes.ApprovalExpired,
                $"Nobody decided the approval of the call of '{expired.Tool}' in step {cursor.Step} in time, and its rule ends the run when that happens."), events, ct);
        }

        return await ExecuteAsync(cursor, segment, run, agent.Definition, step, history, events, ender, decided, budget, telemetry, ct);
    }

    private async ValueTask<StepOutcome> ExecuteAsync(RunCursor cursor, IRunSegment segment, RunRecord run, AgentDefinition agent, StepRecord? step,
        IReadOnlyList<StoredMessage> history, RunEventWriter events, RunEnder ender, ISet<string> decided, RunBudget budget, Diagnostics.StepTelemetry telemetry,
        CancellationToken ct)
    {
        var clock = ActiveTimeClock.Start(time);
        if (step is not null)
        {
            // The model call of a step recorded by an earlier segment, such as one that waited for a decision, is active time of the step.
            clock.Carry(step.Response.StartedAt, step.Response.RespondedAt);
        }

        // The step's cancellation is set to the active time the run has left (design 04, section 6): a limit reached mid-step cancels the step,
        // what it recorded stays in the journal, and the run ends with the reason.
        var remaining = budget.RemainingActiveTime - clock.Carried;
        using var limit = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var token = linked.Token;
        var loggers = services.GetService<ILoggerFactory>();
        var logger = loggers?.CreateLogger<RunStepper>() ?? (ILogger)NullLogger.Instance;
        var hooks = Hooks.HookPipeline.For(agent, services);
        var execution = new StepExecution(run, agent, cursor.Step, step, journal, services)
        {
            Events = events,
            Hooks = hooks,
            OutputRepairs = OutputContract.RepairsIn(history, run.Id),
        };
        foreach (var call in decided)
        {
            execution.DecidedHere.Add(call);
        }

        var context = new RunModelContext(run.Tenant, run.Id, run.Session, run.User, agent, new ModelBudget(run.Limits.MaxTokens, run.Limits.MaxCost, budget.TokensUsed, budget.CostUsed), time, agent.Parameters);
        context.BeginStep(cursor.Step, remaining);
        var recorder = new ToolInvocationRecorder(execution, time, logger);
        IReadOnlyList<ChatMessage> messages;
        StepConversation? conversation = null;

        // A child that a tool of this step starts joins the run's tree, through the run's segment (design 04, section 10.2; WP-7.1).
        using var scope = Orchestration.RunScope.Enter(run, cursor.Step, segment);
        try
        {
            // The calls of a response are handed at once where the run lets several run (WP-1.11); the model-call hooks sit beneath the journal,
            // so that a replayed step never asks them and the journal holds what they return (WP-1.10).
            var chain = new ModelChainFactory(services).Create(context, execution, f =>
                {
                    f.FunctionInvoker = recorder.InvokeAsync;
                    f.AllowConcurrentInvocation = ParallelToolGate.Concurrent(run.Limits);
                },
                hooks.HasModelCallHooks ? beneath => new Hooks.ModelCallHookChatClient(beneath, context, hooks, services, execution.HookChanges.Add) : null);

            // A replayed step reaches no model, so the route is not resolved and no parameter is dropped for it.
            IReadOnlyList<ModelDescriptor> route = step is null
                ? await new StepModelClientFactory(services.GetRequiredService<IModelGateway>(), services.GetService<IModelCatalogue>()).ResolveAsync(context, token)
                : [];
            var streaming = Streaming && route.All(m => m.Has(ModelCapabilities.Streaming));
            if (streaming)
            {
                // An agent that releases its output only after its guardrails holds the deltas until they pass the answer (WP-2.8).
                var hold = execution.Hold = Guardrails.OutputHold.For(services, agent);
                context.OnUpdate = hold is null ? (update, c) => events.DeltaAsync(cursor.Step, update, c) : (update, _) => hold.Keep(update);
            }

            // Structured output, a dry run and several calls in one response are asked for in the step's options (WP-1.11).
            var options = InnerAgentFactory.Options(agent, context.Parameters, route, logger);
            OutputContract.Apply(options, agent, route, logger);
            DryRunMode.Apply(options, run);
            ParallelToolGate.Apply(options, run.Limits, route);

            // The agent's version, its instructions and the parameters go in the step's request manifest, so that the step can be reconstructed
            // (design 11, section 6; WP-8.3).
            RequestManifestParts.Add(context, run, agent, options);
            // The history comes through the session store's provider and the context through each provider's journal (WP-5.1, WP-5.3).
            conversation = await StepConversation.OpenAsync(services, sessions, run, agent, cursor.Step, history, context, token);
            var inner = InnerAgentFactory.Create(chain, agent, options, loggers, services, conversation.History, conversation.ContextProviders);

            // The framework's span of the inner agent, under Prism-Agents' source, with its content switch set from the policy and never from the
            // environment (design 11, sections 1 and 5; WP-8.1).
            using var instrumented = new OpenTelemetryAgent(inner, Diagnostics.PrismAgentsTelemetry.Name) { EnableSensitiveData = telemetry.Capture.FrameworkSensitiveData };
            var session = await conversation.CreateSessionAsync(instrumented, token);
            messages = streaming ? await StreamAsync(instrumented, session, token) : (await instrumented.RunAsync(session, null, token)).Messages.ToList();
            telemetry.Capture.Put(telemetry.Span, Diagnostics.PrismAgentsTelemetryNames.Attributes.StepOutput,
                string.Join('\n', messages.Where(m => m.Role == ChatRole.Assistant && !string.IsNullOrEmpty(m.Text)).Select(m => m.Text)));
        }
        catch (Exception) when (execution.IsSuperseded)
        {
            return new StepOutcome.Superseded(cursor);
        }
        catch (Hooks.HookVetoedException vetoed) when (!execution.Faulted)
        {
            // A model-call hook vetoed, or failed: the call is not made, or its response not recorded, and the run ends (design 04, section 8).
            return await ender.EndAsync(run.Tenant, run.Id, RunBudget.Failed(RunEndReason.HookVetoed, AgentErrorCodes.HookVetoed, vetoed.Message), events, ct);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested && !execution.Faulted)
        {
            return await ender.EndAsync(run.Tenant, run.Id, RunBudget.Failed(RunEndReason.TimeLimit, AgentErrorCodes.RunTimeLimit,
                $"The run's active time of {run.Limits.MaxActiveTime:c} (MaxActiveTime) ended during step {cursor.Step}."), events, ct);
        }
        catch (ContextProviderFailedException e) when (!execution.Faulted)
        {
            // A context provider whose failure ends the run failed or took too long (design 07, section 4).
            return await ender.EndAsync(run.Tenant, run.Id, new RunCompletion
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.KnowledgeUnavailable,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.KnowledgeUnavailable, e.Message, metadata: new Dictionary<string, object?> { ["provider"] = e.Key }),
            }, events, ct);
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
        if (execution.RecordedHere && execution.Step is { } recorded)
        {
            telemetry.AddModelTime(recorded.Response.RespondedAt - recorded.Response.StartedAt);
        }

        if (execution.Ending is { } ending && !execution.EndingCommits)
        {
            // The step ended the run with calls that did not run: it is not committed, and what it recorded stays in the journal.
            return await ender.EndAsync(run.Tenant, run.Id, ending, events, ct);
        }

        if (execution.Waits)
        {
            // Nothing of the step executed: its messages are discarded and nothing is committed (design 04, section 5.5). A call whose child
            // run waits makes the step wait with the child's requests (WP-7.2).
            return Wait(cursor, execution.Step!, execution.ChildRequests);
        }

        var committed = await conversation!.CommittedAsync(messages, ct);
        execution.SessionState = conversation.SessionState;
        var outcome = await new StepCommitter(journal, ender, time).CommitAsync(cursor, segment, execution, committed, clock, ct);
        await conversation.EndedAsync(outcome, committed, ct);
        if (outcome is StepOutcome.Finished)
        {
            // The tokens the run's request carried are dropped once the providers have been told what the run said (design 07, section 6.3).
            (services.GetService<Security.IRunTokens>() as Security.RunUserTokens)?.Release(run.Tenant, run.Id);
        }

        return outcome;
    }

    private static async ValueTask<List<ChatMessage>> StreamAsync(AIAgent agent, AgentSession session, CancellationToken ct)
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
        var answered = false;
        foreach (var call in StepReplayPlanner.Waiting(step))
        {
            var requestId = StepCallScreener.RequestId(run.Id, index, call.CallId);
            if (call.Verdict == ToolVerdict.Input)
            {
                // A question to the user (WP-4.10): the answer is journalled as the call's result (T4), which the model reads when the step runs.
                if (answers.FirstOrDefault(a => string.Equals(a.RequestId, requestId, StringComparison.Ordinal) && a.Input is not null) is { Input: { } input } reply)
                {
                    await journal.RecordResultAsync(run.Tenant, run.Id, index, call.CallId,
                        new ToolResultRecord { Succeeded = true, Result = input.Clone(), CompletedAt = reply.AnsweredAt }, Answered(run, index, call, reply, input), ct);
                    answered = true;
                }

                continue;
            }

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
                Reason = outcome.Reason,
                EffectiveArguments = outcome.Decision == ApprovalDecision.Approved ? outcome.EditedArguments : null,
                At = answer.AnsweredAt,
            });
        }

        if (decisions.Count == 0)
        {
            return answered ? (await journal.ReadAsync(run.Tenant, run.Id, index, ct)).Step ?? step : step;
        }

        await journal.RecordDecisionsAsync(run.Tenant, run.Id, index, decisions, ct);

        // The wait of each approval decided here, from the response that asked for it to its decision (design 11, section 3; WP-8.1).
        var metrics = Diagnostics.AgentMetrics.Of(services);
        foreach (var decision in decisions)
        {
            var tool = step.Calls.FirstOrDefault(c => string.Equals(c.CallId, decision.CallId, StringComparison.Ordinal))?.Tool ?? "unknown";
            metrics.ApprovalDecided(run.Tenant, step.Response.AgentName, tool, decision.Decision.ToString().ToLowerInvariant(), decision.At - step.Response.RespondedAt);
        }
        foreach (var decision in decisions)
        {
            decided.Add(decision.CallId);
        }

        return (await journal.ReadAsync(run.Tenant, run.Id, index, ct)).Step ?? step;
    }

    // A question's time limit runs from the response that asked it, which the journal keeps, so every process computes the same expiry
    // (Prism:Agents:Approvals:QuestionExpiry; design 08, section 4.6).
    private StepOutcome.Wait Wait(RunCursor cursor, StepRecord step, IReadOnlyList<PendingRequest>? children = null)
    {
        var expiry = services.GetService<Microsoft.Extensions.Options.IOptions<PrismAgentsOptions>>()?.Value.Approvals?.QuestionExpiry;
        return Wait(cursor, step, expiry is { } limit ? step.Response.RespondedAt + limit : null, children);
    }

    private static StepOutcome.Wait Wait(RunCursor cursor, StepRecord step, DateTimeOffset? questionExpiresAt, IReadOnlyList<PendingRequest>? children) =>
        new(cursor, [.. StepReplayPlanner.Waiting(step).Select(c => c.Verdict == ToolVerdict.Input
            ? new PendingRequest(StepCallScreener.RequestId(cursor.Run, cursor.Step, c.CallId), PendingRequestKind.Input)
            {
                Step = cursor.Step,
                CallId = c.CallId,
                Tool = c.Tool,
                Question = Question(c),
                AnswerSchema = AnswerSchema(c),
                ExpiresAt = questionExpiresAt,
            }
            : new PendingRequest(StepCallScreener.RequestId(cursor.Run, cursor.Step, c.CallId), PendingRequestKind.Approval)
            {
                Step = cursor.Step,
                CallId = c.CallId,
                Tool = c.Tool,
                Approval = c.Approval,
            }), .. children ?? []]);

    // The question of an ask_user call, and the schema of its answer, from its arguments as screening left them (WP-4.10).
    private static string? Question(ToolCallView call) =>
        (call.EffectiveArguments ?? call.Arguments) is { ValueKind: System.Text.Json.JsonValueKind.Object } arguments && arguments.TryGetProperty("question", out var text)
            && text.ValueKind == System.Text.Json.JsonValueKind.String ? text.GetString() : null;

    private static System.Text.Json.JsonElement? AnswerSchema(ToolCallView call) =>
        (call.EffectiveArguments ?? call.Arguments) is { ValueKind: System.Text.Json.JsonValueKind.Object } arguments && arguments.TryGetProperty("answer_schema", out var schema)
            && schema.ValueKind == System.Text.Json.JsonValueKind.Object ? schema.Clone() : null;

    // The audit record of a question answered: the call's result came from the user who answered it, not from a tool (design 09, section 8.1).
    // A question whose time limit passed is answered by the host, as "system:expiry" (design 08, section 4.6): the system is its actor.
    private static AuditRecordDraft Answered(RunRecord run, int index, ToolCallView call, RequestAnswer reply, System.Text.Json.JsonElement input) => new()
    {
        ActorKind = string.Equals(reply.AnsweredBy, "system:expiry", StringComparison.Ordinal) ? Audit.AuditActorKinds.System : Audit.AuditActorKinds.User,
        ActorId = reply.AnsweredBy,
        Action = Audit.AuditActions.ToolCall,
        TargetKind = "tool",
        TargetId = call.Tool,
        Outcome = Audit.AuditOutcomes.Succeeded,
        Run = run.Id,
        Details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["step"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["call_id"] = call.CallId,
            ["attempt"] = "1",
            ["risk"] = call.Risk.ToString(),
            ["arguments_sha256"] = call.ArgumentsSha256,
            ["result_sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input.GetRawText()))),
            ["answered_by"] = reply.AnsweredBy,
        },
        At = reply.AnsweredAt,
    };

    private static ToolCallView? ExpiredToEnd(StepRecord step) =>
        step.Calls.FirstOrDefault(c => c.Decision == ToolDecisionKind.Expired && c.Approval?.Approvers.OnExpiry == Approvals.ApprovalExpiryAction.EndRun);
}
