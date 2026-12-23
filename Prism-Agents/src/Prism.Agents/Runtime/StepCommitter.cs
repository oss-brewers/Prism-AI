using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Commits a step (design 02, section 6, T5; design 04, section 5.3, steps 8 and 9; STO-5): the messages the step added, without
/// the barrier's marker, the usage of its model call, the active time of the segment, and the end of the run when the response was the final
/// answer. The commit is conditional on the run's next step: <see cref="StepCommitResult.AlreadyCommitted"/> is success, and
/// <see cref="StepCommitResult.Superseded"/> abandons the segment, which has written nothing.</summary>
internal sealed class StepCommitter(IStepJournal journal, TimeProvider time)
{
    public async ValueTask<StepOutcome> CommitAsync(RunCursor cursor, IRunSegment segment, StepExecution execution, IReadOnlyList<ChatMessage> messages,
        long startedAt, CancellationToken ct)
    {
        var step = execution.Step ?? throw new InvalidOperationException($"Step {cursor.Step} ended without a recorded response (T1).");
        var run = execution.Run;
        var now = time.GetUtcNow();

        // A response with no call is the final answer (design 04, section 5.3, step 9). Its validation as structured output and the output
        // guardrails join with WP-1.11 and WP-2.8.
        var completion = step.Calls.Count == 0
            ? new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = StepUsageReader.ToResponse(step.Response).Text }
            : null;
        var added = messages.Where(m => !StepBarrier.IsMarker(m)).Select((m, i) => NewMessage.From(m, now, run.Id, cursor.Step, i)).ToList();
        var result = await journal.CommitStepAsync(run.Tenant, run.Id, cursor.Step, new StepCommit
        {
            Writer = segment.HostInstance,
            Messages = added,
            Usage = step.Response.Usage,
            ActiveTime = time.GetElapsedTime(startedAt),
            End = completion is null ? null : new RunEnd { Reason = completion.Reason, Status = completion.Status, Output = completion.Output },
            CommittedAt = now,
        }, ct);
        return result switch
        {
            StepCommitResult.Superseded => new StepOutcome.Superseded(cursor),
            _ when completion is not null => new StepOutcome.Finished(completion),
            _ => new StepOutcome.Continue(cursor.Next()),
        };
    }
}
