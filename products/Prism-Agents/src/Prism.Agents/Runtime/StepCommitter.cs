using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Commits a step (design 02, section 6, T5; design 04, section 5.3, steps 8 and 9; STO-5): the messages the step added, without
/// the barrier's marker, each with its ordinal in the step; the usage of its model call; the active time of the step; and the end of the run
/// when the response was the final answer or the step ended the run with its calls settled. The commit is conditional on the run's next step:
/// <see cref="StepCommitResult.AlreadyCommitted"/> is success, and <see cref="StepCommitResult.Superseded"/> abandons the segment, which has
/// written nothing. A committed step emits <c>step.completed</c>, and a step that ended the run has <see cref="RunEnder"/> emit its last
/// event.</summary>
internal sealed class StepCommitter(IStepJournal journal, RunEnder ender, TimeProvider time)
{
    public async ValueTask<StepOutcome> CommitAsync(RunCursor cursor, IRunSegment segment, StepExecution execution, IReadOnlyList<ChatMessage> messages,
        ActiveTimeClock clock, CancellationToken ct)
    {
        var step = execution.Step ?? throw new InvalidOperationException($"Step {cursor.Step} ended without a recorded response (T1).");
        var run = execution.Run;
        var now = time.GetUtcNow();

        // A response with no call is the final answer (design 04, section 5.3, step 9): checked against the agent's output schema, or repaired
        // in another step (WP-1.11), then judged by the after-run hooks (WP-1.10).
        var completion = execution.Ending;
        var (repair, judged) = ((ChatMessage?)null, false);
        if (completion is null && step.Calls.Count == 0)
        {
            (completion, repair, judged) = await FinalAsync(cursor, execution, step, ct);
        }

        // The output guardrails judge the final answer once it is valid, before the commit (design 06, section 9; WP-2.8); held deltas are
        // released here, or dropped with a block.
        (completion, messages) = await Guardrails.OutputGuardrailCheck.ApplyAsync(segment, execution, completion, messages, ct);
        var added = WithoutUnansweredCalls(messages.Where(m => !StepBarrier.IsMarker(m)), step).Select((m, i) => NewMessage.From(m, now, run.Id, cursor.Step, i)).ToList();
        if (repair is not null)
        {
            // The repair request follows the answer in the session, from the user's side, marked so that a resumed run counts it (WP-1.11).
            added.Add(NewMessage.From(repair, now, run.Id, cursor.Step, added.Count) with { AuthorAgent = OutputContract.RepairAuthor });
        }
        var activeTime = clock.Elapsed;

        // A handoff of the step, read from its journal, moves the conversation to its target in the step's commit (WP-7.3); a run's first step
        // records the agent that holds the session's conversation, so that a session follows a run started with another agent.
        // The results of the step's calls are in the journal, not in the record the step read at T1.
        var handoff = step.Calls.Any(c => Orchestration.OrchestrationTools.HandoffTarget(execution.Agent, c.Tool) is not null)
            ? Orchestration.OrchestrationTools.HandoffOf((await journal.ReadAsync(run.Tenant, run.Id, cursor.Step, ct)).Step ?? step, execution.Agent)
            : null;
        // The commit's span and time (design 11, sections 2 and 3; WP-8.1).
        using var span = Diagnostics.AgentSpans.StartChild(Diagnostics.PrismAgentsTelemetryNames.Spans.StepCommit, run, cursor.Step);
        span?.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.StoreKind, journal.Descriptor.Id);
        var committing = time.GetTimestamp();
        var result = await journal.CommitStepAsync(run.Tenant, run.Id, cursor.Step, new StepCommit
        {
            Writer = segment.HostInstance,
            Messages = added,
            SessionState = execution.SessionState,
            ActiveAgent = handoff?.Target ?? (cursor.Step == 0 ? execution.Agent.Name : null),
            ActiveAgentVersion = handoff is { } to ? await PinAsync(run, to.Target, execution.Services, ct) : cursor.Step == 0 ? VersionOf(run, execution.Agent.Name) : null,
            Usage = step.Response.Usage,
            ActiveTime = activeTime,
            End = completion is null
                ? null
                : new RunEnd { Reason = completion.Reason, Status = completion.Status, Output = completion.Output, StructuredOutput = completion.StructuredOutput, Error = completion.Error },
            CommittedAt = now,
        }, ct);
        span?.Stop();
        Diagnostics.StepTelemetry.Current?.Committed(time.GetElapsedTime(committing));
        if (result == StepCommitResult.Superseded)
        {
            return new StepOutcome.Superseded(cursor);
        }

        if (result == StepCommitResult.Committed && execution.Events is { } events)
        {
            await events.StepCompletedAsync(cursor.Step, step.Response.Usage, activeTime, ct);
            if (handoff is { } moved)
            {
                await events.HandoffAsync(cursor.Step, execution.Agent.Name, moved.Target, moved.CallId, moved.Reason, ct);
            }
        }

        if (completion is null)
        {
            return new StepOutcome.Continue(cursor.Next());
        }

        return result == StepCommitResult.Committed
            ? await ender.CommittedAsync(run with { NextStep = cursor.Step + 1 }, completion, execution.Events, judged, ct)
            : new StepOutcome.Finished(completion);
    }

    // The final answer: valid against the schema, or a repair to ask for while repairs remain, or output.invalid with the last answer and its
    // errors (design 04, section 9.1). A valid answer is judged by the after-run hooks: a change replaces the output, and a veto ends the run
    // with hook.vetoed and withholds the output (design 04, section 8).
    private async ValueTask<(RunCompletion? Completion, ChatMessage? Repair, bool Judged)> FinalAsync(RunCursor cursor, StepExecution execution, StepRecord step,
        CancellationToken ct)
    {
        var run = execution.Run;
        var response = StepUsageReader.ToResponse(step.Response);
        var text = response.Text;
        if (string.IsNullOrWhiteSpace(text) && FunctionCalls(response).Any())
        {
            // Every call of the response is marked informational, so none is run, and there is no answer either: nothing the run can go on
            // with or end with, as from a response the model got wrong (STATUS.md, section 4).
            return (new RunCompletion
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.ModelFailed,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.ModelBadResponse, string.Create(CultureInfo.InvariantCulture,
                    $"The response of step {cursor.Step} holds no answer, and every tool call it holds is marked informational, so none is run.")),
            }, null, false);
        }

        var completion = new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = text };
        if (execution.Agent.Output is { } output)
        {
            var (value, errors) = OutputContract.Check(output, text);
            if (errors.Count > 0)
            {
                if (execution.OutputRepairs < run.Limits.MaxOutputRepairs)
                {
                    return (null, OutputContract.RepairRequest(output, errors), false);
                }

                return (new RunCompletion
                {
                    Status = RunStatus.Failed,
                    Reason = RunEndReason.OutputInvalid,
                    Output = text,
                    Error = AgentErrorCatalogue.Create(AgentErrorCodes.OutputInvalid, string.Create(CultureInfo.InvariantCulture,
                        $"The answer does not match the schema of '{output.Name}' after {execution.OutputRepairs} repairs (MaxOutputRepairs): {string.Join("; ", errors)}")),
                }, null, false);
            }

            completion = completion with { StructuredOutput = value };
        }

        if (execution.Hooks is not { HasRunHooks: true } hooks || execution.Services is not { } services)
        {
            return (completion, null, false);
        }

        var outcome = await hooks.AfterRunAsync(await RunHooks.ContextAsync(run, execution.Agent, services, ct),
            await RunHooks.ResultAsync(run, completion, cursor.Step + 1, journal, ct), ct);
        if (outcome.Veto is { } reason)
        {
            return (new RunCompletion
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.HookVetoed,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.HookVetoed, $"A hook vetoed the run's output: {reason}"),
            }, null, true);
        }

        return (outcome.Changed ? completion with { Output = outcome.Value.Output, StructuredOutput = outcome.Value.StructuredOutput } : completion, null, true);
    }

    // The version a handoff's target runs at from the next step, pinned on the run's record by the commit (STA-16): the starting agent's is the
    // run's; another's is the version the catalogue holds for it now, which a step entered again after a stop before the commit reads again.
    private static async ValueTask<string?> PinAsync(RunRecord run, string target, IServiceProvider? services, CancellationToken ct)
    {
        if (VersionOf(run, target) is { } known)
        {
            return known;
        }

        return services?.GetService(typeof(IAgentCatalog)) is IAgentCatalog catalog && await catalog.FindAsync(target, null, run.Tenant, ct) is { } agent ? agent.Version : null;
    }

    // The version the run already holds for an agent: the starting agent's, or the pinned version of the agent that holds the conversation.
    private static string? VersionOf(RunRecord run, string agent) =>
        string.Equals(agent, run.AgentName, StringComparison.Ordinal) ? run.AgentVersion
        : string.Equals(agent, run.ActiveAgent, StringComparison.Ordinal) ? run.ActiveAgentVersion
        : null;

    // The function calls of a response, whether or not they are run.
    private static IEnumerable<FunctionCallContent> FunctionCalls(ChatResponse response) => response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>();

    // A call that is not a call of the step (marked informational, so never run) and that has no result in the step is left out of what the
    // session keeps: a later request would send a call without its result, which a provider refuses (design 04, section 12, B10).
    private static IEnumerable<ChatMessage> WithoutUnansweredCalls(IEnumerable<ChatMessage> messages, StepRecord step)
    {
        var list = messages.ToList();
        var answered = new HashSet<string>(list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId), StringComparer.Ordinal);
        answered.UnionWith(step.Calls.Select(c => c.CallId));
        foreach (var message in list)
        {
            if (!message.Contents.OfType<FunctionCallContent>().Any(c => !answered.Contains(c.CallId)))
            {
                yield return message;
                continue;
            }

            var kept = message.Contents.Where(c => c is not FunctionCallContent call || answered.Contains(call.CallId)).ToList();
            if (kept.Count > 0)
            {
                var copy = message.Clone();
                copy.Contents = kept;
                yield return copy;
            }
        }
    }
}
