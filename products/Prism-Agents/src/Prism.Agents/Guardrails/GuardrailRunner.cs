using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Prism.Agents.Guardrails;

/// <summary>Runs the guardrails of one stage in order (design 06, section 9; SEC-1, SEC-9): each with its own time limit; a change feeds the next
/// guardrail; the first block, or the first escalation, ends the stage. A guardrail that throws, answers nothing, or does not answer within its
/// time blocks, with <c>guardrail.unavailable</c>: no failure of a guardrail lets content through.</summary>
/// <param name="time">The clock of the time limits.</param>
/// <param name="timeout">How long each guardrail may take (design 06, section 9: ten seconds by default).</param>
/// <param name="logger">Where a guardrail that failed is reported.</param>
internal sealed class GuardrailRunner(TimeProvider time, TimeSpan timeout, ILogger logger)
{
    /// <summary>The time limit of a guardrail when none is set: ten seconds (design 06, section 9).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Runs the guardrails of a stage over what they judge.</summary>
    /// <typeparam name="TContext">What the stage's guardrails are given.</typeparam>
    /// <param name="stage">The stage.</param>
    /// <param name="guardrails">The guardrails, in order: each identifier and its check.</param>
    /// <param name="context">What the first guardrail judges.</param>
    /// <param name="apply">What the next guardrail judges after a change: the context with the replacement.</param>
    /// <param name="ct">Cancels the stage; a cancellation is not a verdict.</param>
    /// <returns>The outcome: what passed, or the block or escalation that ended the stage, with every verdict that was not an allow.</returns>
    public async ValueTask<GuardrailOutcome<TContext>> RunAsync<TContext>(GuardrailStage stage, IReadOnlyList<(string Id, Func<TContext, CancellationToken, ValueTask<GuardrailVerdict>> Check)> guardrails,
        TContext context, Func<TContext, JsonElement, TContext> apply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        ArgumentNullException.ThrowIfNull(apply);
        var notes = new List<GuardrailNote>();
        foreach (var (id, check) in guardrails)
        {
            var (verdict, failed) = await AskAsync(stage, id, check, context, ct);
            switch (verdict)
            {
                case GuardrailVerdict.Change change:
                    notes.Add(new GuardrailNote(id, "change", change.Reason, false));
                    context = apply(context, change.Replacement.Clone());
                    break;
                case GuardrailVerdict.Block block:
                    notes.Add(new GuardrailNote(id, "block", block.Reason, failed));
                    return new GuardrailOutcome<TContext>(context, notes[^1], notes);
                case GuardrailVerdict.Escalate escalate:
                    notes.Add(new GuardrailNote(id, "escalate", escalate.Reason, false));
                    return new GuardrailOutcome<TContext>(context, notes[^1], notes);
            }
        }

        return new GuardrailOutcome<TContext>(context, null, notes);
    }

    private async ValueTask<(GuardrailVerdict Verdict, bool Failed)> AskAsync<TContext>(GuardrailStage stage, string id, Func<TContext, CancellationToken, ValueTask<GuardrailVerdict>> check,
        TContext context, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // The deadline starts before the guardrail is asked, so that its time is counted from the moment it could begin.
        var deadline = Task.Delay(timeout, time, budget.Token);
        Task<GuardrailVerdict> work;
        try
        {
            work = check(context, budget.Token).AsTask();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await budget.CancelAsync();
            return (Failed(stage, id, exception, timedOut: false), true);
        }

        var first = await Task.WhenAny(work, deadline);
        ct.ThrowIfCancellationRequested();
        await budget.CancelAsync();
        if (first != work)
        {
            // The guardrail is abandoned; what it throws later is observed here, so that it is not an unobserved exception.
            _ = work.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return (Failed(stage, id, null, timedOut: true), true);
        }

        try
        {
            return await work is { } verdict ? (verdict, false) : (Failed(stage, id, null, timedOut: false), true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Failed(stage, id, exception, timedOut: false), true);
        }
    }

    private GuardrailVerdict.Block Failed(GuardrailStage stage, string id, Exception? exception, bool timedOut)
    {
        logger.LogWarning(exception, "The {Stage} guardrail {Guardrail} failed closed: it {Failure}.", stage, id, timedOut ? "did not answer in time" : "failed");
        return new GuardrailVerdict.Block(timedOut ? $"The guardrail '{id}' did not answer in time." : $"The guardrail '{id}' could not be evaluated.");
    }
}

/// <summary>A verdict of a guardrail that was not an allow: what is recorded as <c>guardrail.verdict</c>.</summary>
/// <param name="Guardrail">The guardrail's identifier.</param>
/// <param name="Verdict"><c>change</c>, <c>block</c> or <c>escalate</c>.</param>
/// <param name="Reason">Why.</param>
/// <param name="Failed">Whether the guardrail blocked because it failed or did not answer (<c>guardrail.unavailable</c>).</param>
internal sealed record GuardrailNote(string Guardrail, string Verdict, string Reason, bool Failed)
{
    /// <summary>The code of a block: <c>guardrail.unavailable</c> for a failure, <c>guardrail.blocked</c> otherwise.</summary>
    public string Code => Failed ? AgentErrorCodes.GuardrailUnavailable : AgentErrorCodes.GuardrailBlocked;
}

/// <summary>What a stage of guardrails decided.</summary>
/// <typeparam name="TContext">What the stage judged.</typeparam>
/// <param name="Context">What passed, with every change applied.</param>
/// <param name="Stop">The block or escalation that ended the stage; null when everything passed.</param>
/// <param name="Notes">Every verdict that was not an allow, in order.</param>
internal sealed record GuardrailOutcome<TContext>(TContext Context, GuardrailNote? Stop, IReadOnlyList<GuardrailNote> Notes)
{
    /// <summary>Whether what was judged may go on.</summary>
    public bool Passed => Stop is null;
}
