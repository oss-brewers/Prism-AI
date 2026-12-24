using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Runtime;

/// <summary>A dry run (design 04, section 9.5; design 06, section 11; AGT-17): read-only tools run as usual; a call of a tool classed as
/// state-changing or destructive is not executed, and the pipeline returns "not executed: dry run" with the call that would have been made, and
/// records the call with that outcome. The model is told in its instructions that the run is a dry run, and the run, its result and every one of
/// its events are marked, so that it is never mistaken for a real one.</summary>
internal static class DryRunMode
{
    /// <summary>What the model is told about a dry run.</summary>
    public const string Instruction =
        "This run is a dry run. Tools that read run as usual. A tool that would change something is not executed: its call returns \"not executed: dry run\" with the call that would have been made. Say what you would have done, and do not claim that a change was made.";

    /// <summary>The status a call that was not executed returns.</summary>
    public const string NotExecuted = "not executed: dry run";

    /// <summary>Tells the model, in the instructions of a dry run's model call, that the run is a dry run.</summary>
    /// <param name="options">The options of the step's model call.</param>
    /// <param name="run">The run.</param>
    public static void Apply(ChatOptions options, RunRecord run)
    {
        if (run.DryRun)
        {
            options.Instructions = string.IsNullOrEmpty(options.Instructions) ? Instruction : options.Instructions + "\n\n" + Instruction;
        }
    }

    /// <summary>Whether a call is not executed: the run is a dry run and the tool has side effects.</summary>
    /// <param name="run">The run.</param>
    /// <param name="risk">The tool's risk class.</param>
    /// <returns>True when it is not executed.</returns>
    public static bool Skips(RunRecord run, ToolRisk risk) => run.DryRun && risk != ToolRisk.ReadOnly;

    /// <summary>What a call that was not executed returns: the status, and the call that would have been made.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">The arguments it would have run with.</param>
    /// <returns>The result, as JSON.</returns>
    public static JsonElement Result(string tool, JsonElement arguments)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("status", NotExecuted);
            w.WriteString("tool", tool);
            w.WritePropertyName("arguments");
            arguments.WriteTo(w);
            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>Records a call that a dry run does not execute: no start (T3), since nothing ran; its result (T4), with the audit record of a
    /// call not executed; and <c>tool.completed</c> with <see cref="ToolCallOutcome.NotExecuted"/>.</summary>
    /// <param name="execution">The step's segment.</param>
    /// <param name="call">The call.</param>
    /// <param name="time">The host's clock.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>What the model reads.</returns>
    public static async ValueTask<JsonElement> RecordAsync(StepExecution execution, ToolCallView call, TimeProvider time, CancellationToken ct)
    {
        var run = execution.Run;
        var result = Result(call.Tool, call.EffectiveArguments ?? call.Arguments);
        var at = time.GetUtcNow();
        await execution.Journal.RecordResultAsync(run.Tenant, run.Id, execution.Index, call.CallId, new ToolResultRecord { Succeeded = true, Result = result, CompletedAt = at },
            new AuditRecordDraft
            {
                ActorKind = "agent",
                ActorId = execution.Agent.Name,
                Action = "tool.call",
                TargetKind = "tool",
                TargetId = call.Tool,
                Outcome = "not_executed",
                Run = run.Id,
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["step"] = execution.Index.ToString(CultureInfo.InvariantCulture),
                    ["call_id"] = call.CallId,
                    ["risk"] = call.Risk.ToString(),
                    ["arguments_sha256"] = call.ArgumentsSha256,
                    ["dry_run"] = "true",
                },
                At = at,
            }, ct);
        if (execution.Events is { } events)
        {
            await events.ToolCompletedAsync(execution.Index, call, ToolCallOutcome.NotExecuted, TimeSpan.Zero, null, ct);
        }

        return result;
    }
}
