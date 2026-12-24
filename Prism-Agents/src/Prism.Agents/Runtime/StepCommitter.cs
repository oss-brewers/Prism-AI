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

        // A response with no call is the final answer (design 04, section 5.3, step 9). Its validation as structured output and the output
        // guardrails join with WP-1.11 and WP-2.8.
        var completion = execution.Ending ?? (step.Calls.Count == 0
            ? new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = StepUsageReader.ToResponse(step.Response).Text }
            : null);
        var added = messages.Where(m => !StepBarrier.IsMarker(m)).Select((m, i) => NewMessage.From(m, now, run.Id, cursor.Step, i)).ToList();
        var activeTime = clock.Elapsed;
        var result = await journal.CommitStepAsync(run.Tenant, run.Id, cursor.Step, new StepCommit
        {
            Writer = segment.HostInstance,
            Messages = added,
            Usage = step.Response.Usage,
            ActiveTime = activeTime,
            End = completion is null
                ? null
                : new RunEnd { Reason = completion.Reason, Status = completion.Status, Output = completion.Output, StructuredOutput = completion.StructuredOutput, Error = completion.Error },
            CommittedAt = now,
        }, ct);
        if (result == StepCommitResult.Superseded)
        {
            return new StepOutcome.Superseded(cursor);
        }

        if (result == StepCommitResult.Committed && execution.Events is { } events)
        {
            await events.StepCompletedAsync(cursor.Step, step.Response.Usage, activeTime, ct);
        }

        if (completion is null)
        {
            return new StepOutcome.Continue(cursor.Next());
        }

        return result == StepCommitResult.Committed
            ? await ender.CommittedAsync(run with { NextStep = cursor.Step + 1 }, completion, execution.Events, ct)
            : new StepOutcome.Finished(completion);
    }
}
