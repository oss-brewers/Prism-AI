using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;

namespace Prism.Agents.Guardrails;

/// <summary>The output guardrails (design 06, section 9; design 04, section 5.3, step 9; SEC-1), on a run's final answer before the step that
/// gives it is committed: a change replaces the output the run ends with and the answer the session keeps; a block ends the run failed with
/// <c>guardrail.blocked</c> (or <c>guardrail.unavailable</c> when a guardrail failed or did not answer in time), and the answer is withheld from
/// the result and the session. An escalation of the output to a person is not supported yet, and blocks (fail closed). Every verdict that is
/// not an allow is a <c>guardrail.verdict</c> event and an audit record. With <see cref="OutputRelease.AfterGuardrails"/> the deltas of the
/// answer were held (<see cref="OutputHold"/>), and are released here only once the guardrails have passed it.</summary>
internal static class OutputGuardrailCheck
{
    /// <summary>The completion and the messages the step commits, after the output guardrails.</summary>
    /// <param name="segment">The segment, which the verdicts and the released deltas are emitted through.</param>
    /// <param name="execution">The step.</param>
    /// <param name="completion">How the run ends with the step, or null when it goes on.</param>
    /// <param name="messages">The messages the step adds to the session.</param>
    /// <param name="ct">Cancels the checks.</param>
    /// <returns>The completion and the messages, changed or withheld where a guardrail said so.</returns>
    public static async ValueTask<(RunCompletion? Completion, IReadOnlyList<ChatMessage> Messages)> ApplyAsync(IRunSegment segment, StepExecution execution,
        RunCompletion? completion, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        var hold = execution.Hold;
        var services = execution.Services;
        var final = execution.Ending is null && completion is { Status: RunStatus.Completed } && execution.Step is { Calls.Count: 0 };
        var guardrails = services is null || !final ? [] : GuardrailServices.Output(services, execution.Agent);
        if (guardrails.Count == 0 || services is null || completion is null)
        {
            await ReleaseAsync(hold, execution, null, ct);
            return (completion, messages);
        }

        var run = execution.Run;
        var context = new OutputGuardrailContext(run.Tenant, run.Id, execution.Agent.Name, execution.Index, completion.Output, completion.StructuredOutput,
            run.User is { } user ? new RunPrincipal(user) : null);
        var outcome = await GuardrailServices.Runner(services).RunAsync(GuardrailStage.Output, guardrails, context, Replace, ct);
        foreach (var note in outcome.Notes)
        {
            await segment.EmitAsync(new GuardrailVerdictEvent
            {
                Run = run.Id,
                RootRun = run.RootRun,
                ParentRun = run.ParentRun,
                Agent = run.ActiveAgent ?? run.AgentName,
                Step = execution.Index,
                At = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
                Guardrail = note.Guardrail,
                Stage = GuardrailStage.Output,
                Verdict = note.Verdict,
                Reason = note.Reason,
            }, ct);
        }

        await GuardrailServices.AuditAsync(services, run.Tenant, run.Id, GuardrailStage.Output, execution.Agent.Name, outcome.Notes, null, execution.Index, ct);
        if (outcome.Stop is { } stop)
        {
            // Nothing of the answer is kept or released: the result and the session withhold it.
            hold?.Discard();
            var message = stop.Failed
                ? $"The output could not be checked by the guardrail '{stop.Guardrail}', so it was withheld."
                : stop.Verdict == "escalate"
                    ? $"The guardrail '{stop.Guardrail}' asked for a person to review the output, which this release cannot do; the output was withheld: {stop.Reason}"
                    : $"The guardrail '{stop.Guardrail}' blocked the output: {stop.Reason}";
            return (new RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.GuardrailBlocked, Error = AgentErrorCatalogue.Create(stop.Code == AgentErrorCodes.GuardrailUnavailable ? stop.Code : AgentErrorCodes.GuardrailBlocked, message) },
                [.. messages.Where(m => m.Role != ChatRole.Assistant)]);
        }

        var changed = outcome.Context;
        if (string.Equals(changed.Output, completion.Output, StringComparison.Ordinal) && Same(changed.StructuredOutput, completion.StructuredOutput))
        {
            await ReleaseAsync(hold, execution, null, ct);
            return (completion, messages);
        }

        await ReleaseAsync(hold, execution, changed.Output ?? string.Empty, ct);
        return (completion with { Output = changed.Output, StructuredOutput = changed.StructuredOutput }, Rewrite(messages, changed.Output ?? string.Empty));
    }

    private static bool Same(JsonElement? a, JsonElement? b) => a is null ? b is null : b is not null && JsonElement.DeepEquals(a.Value, b.Value);

    // A change of the output is its text, or the structured output for an agent that produces one; its text is then the JSON.
    private static OutputGuardrailContext Replace(OutputGuardrailContext context, JsonElement replacement) =>
        replacement.ValueKind == JsonValueKind.String
            ? context with { Output = replacement.GetString() }
            : context with { Output = replacement.GetRawText(), StructuredOutput = context.StructuredOutput is null ? null : replacement };

    // The session keeps the answer as the guardrails left it: the last message of the assistant carries the changed text.
    private static List<ChatMessage> Rewrite(IReadOnlyList<ChatMessage> messages, string text)
    {
        var rewritten = messages.ToList();
        var last = rewritten.FindLastIndex(m => m.Role == ChatRole.Assistant);
        if (last >= 0)
        {
            var original = rewritten[last];
            rewritten[last] = new ChatMessage(ChatRole.Assistant, text) { MessageId = original.MessageId, AuthorName = original.AuthorName, CreatedAt = original.CreatedAt };
        }

        return rewritten;
    }

    // The held deltas go out as they were, or, where a guardrail changed the answer, as one delta of the answer it left.
    private static async ValueTask ReleaseAsync(OutputHold? hold, StepExecution execution, string? replacement, CancellationToken ct)
    {
        if (hold is null || execution.Events is not { } events)
        {
            return;
        }

        foreach (var update in hold.Take(replacement))
        {
            await events.DeltaAsync(execution.Index, update, ct);
        }
    }
}

/// <summary>The deltas of a step held back from the stream until the output guardrails have passed the answer (design 06, section 9;
/// <see cref="OutputRelease.AfterGuardrails"/>).</summary>
internal sealed class OutputHold
{
    private readonly Lock _gate = new();
    private readonly List<ChatResponseUpdate> _held = [];

    /// <summary>A hold for a step of the agent, where it releases its output after its guardrails and has output guardrails; otherwise none.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="agent">The agent.</param>
    /// <returns>The hold, or null.</returns>
    public static OutputHold? For(IServiceProvider services, AgentDefinition agent) =>
        agent.Guardrails.Release == OutputRelease.AfterGuardrails && GuardrailServices.Output(services, agent).Count > 0 ? new OutputHold() : null;

    /// <summary>Holds an update.</summary>
    /// <param name="update">The update.</param>
    /// <returns>A completed task.</returns>
    public ValueTask Keep(ChatResponseUpdate update)
    {
        lock (_gate)
        {
            _held.Add(update);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>The updates to release, once: as held, or one update with the replacement text.</summary>
    /// <param name="replacement">The answer a guardrail left, or null to release what was held.</param>
    /// <returns>The updates.</returns>
    public IReadOnlyList<ChatResponseUpdate> Take(string? replacement)
    {
        lock (_gate)
        {
            List<ChatResponseUpdate> taken = replacement is null ? [.. _held] : [new ChatResponseUpdate(ChatRole.Assistant, replacement)];
            _held.Clear();
            return taken;
        }
    }

    /// <summary>Drops what was held: nothing of it is released.</summary>
    public void Discard()
    {
        lock (_gate)
        {
            _held.Clear();
        }
    }
}
