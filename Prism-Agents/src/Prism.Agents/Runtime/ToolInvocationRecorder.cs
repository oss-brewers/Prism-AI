using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Runtime;

/// <summary>The function invoker of a step (design 04, sections 5.3 to 5.5; STA-4, STA-14): what the function-invoking client hands each call
/// to. It ends the loop with the last call of the response, before it does anything that can fail; keeps every call of a response from
/// executing while one of them waits for a decision; returns a recorded result, a denial or a rejection without executing the tool; and
/// otherwise marks a call that can change state started (T3), executes it, and records its result with its audit record (T4). A tool's failure
/// is recorded and told to the model as "the tool failed", never with the exception's message. This is the seam the tool pipeline of phase 2
/// takes over (WP-2.2, WP-2.3): validation, policy, guardrails, timeouts, retries and result limits join there.</summary>
internal sealed class ToolInvocationRecorder(StepExecution execution, TimeProvider time, ILogger logger)
{
    /// <summary>What the pipeline returns for a call while the step waits. It never reaches history, an event or the model: the stepper
    /// discards the step's messages and commits nothing (design 04, section 5.5).</summary>
    internal static readonly JsonElement WaitMarker = JsonSerializer.SerializeToElement("prism.step-waits", AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());

    private static readonly JsonElement Null = JsonElement.Parse("null");

    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, CancellationToken ct)
    {
        var last = context.FunctionCallIndex >= context.FunctionCount - 1;
        if (last)
        {
            context.Terminate = true;
        }

        try
        {
            execution.ThrowIfFaulted();
            return await InvokeCoreAsync(context, last, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A write of the journal failed: nothing more of the step executes, and the stepper throws it again (probe B8).
            context.Terminate = true;
            execution.Fail(e);
            throw;
        }
    }

    private async ValueTask<object?> InvokeCoreAsync(FunctionInvocationContext context, bool last, CancellationToken ct)
    {
        var step = execution.Step ?? throw new InvalidOperationException($"A call of step {execution.Index} is invoked before the step's response is recorded (T1).");
        if (StepReplayPlanner.Waiting(step).Count > 0)
        {
            context.Terminate = true;
            execution.MarkWaiting();
            return WaitMarker;
        }

        var callId = context.CallContent.CallId;
        var call = step.Calls.FirstOrDefault(c => string.Equals(c.CallId, callId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Step {execution.Index} has no recorded call '{callId}'.");
        switch (StepReplayPlanner.Plan(call))
        {
            case CallAction.ReturnResult:
                return call.Result?.Clone() ?? Null;
            case CallAction.ReturnDenial:
                EndRunOnDenial(context, call, last);
                return Text(call.VerdictReason ?? $"The call of '{call.Tool}' was refused.");
            case CallAction.ReturnRejection:
                if (execution.DecidedHere.Contains(call.CallId) && execution.Events is { } rejected)
                {
                    await rejected.ToolCompletedAsync(execution.Index, call, ToolCallOutcome.Rejected, null, null, ct);
                }

                return Text($"The call of '{call.Tool}' was rejected{(call.DecidedBy is { } by ? " by " + by : string.Empty)}, and it did not run.");
            default:
                var result = await ExecuteAsync(context, call, last, ct);

                // A tool may set Terminate itself; the step still ends after the calls of its response, every one of them settled, so that it
                // can be committed (design 02, section 6). A failed tool that ends the run ends the step at once.
                context.Terminate = last || execution.Ending is not null;
                return result;
        }
    }

    private async ValueTask<JsonElement> ExecuteAsync(FunctionInvocationContext context, ToolCallView call, bool last, CancellationToken ct)
    {
        var run = execution.Run;
        var journal = execution.Journal;
        var attempt = call.Risk == ToolRisk.ReadOnly
            ? call.Attempts + 1
            : await journal.MarkCallStartedAsync(run.Tenant, run.Id, execution.Index, call.CallId, time.GetUtcNow(), ct);
        if (execution.Events is { } events)
        {
            await events.ToolStartedAsync(execution.Index, call, attempt, ct);
        }

        var started = time.GetTimestamp();
        var arguments = call.EffectiveArguments is { } edited ? Edited(edited, context.Arguments) : context.Arguments;
        JsonElement result;
        string? errorCode = null;
        try
        {
            // Arguments that an approver edited are validated again before the tool sees them (design 06, section 4.1).
            if (EditErrors(call) is { } errors)
            {
                result = Text(DenialResult.Text(call.Tool, errors));
                errorCode = AgentErrorCodes.ToolArgumentsInvalid;
            }
            else
            {
                result = ToJson(await ToolCallPipeline.InvokeAsync(context.Function, arguments, ToolContextOf(context, call, attempt, ct), ct));
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var id = string.Create(CultureInfo.InvariantCulture, $"{StepCallScreener.RequestId(run.Id, execution.Index, call.CallId)}#{attempt}");
            logger.LogWarning(e, "The tool {Tool} failed in step {Step} of the run {Run}; error {ErrorId}.", call.Tool, execution.Index, run.Id, id);
            result = Text($"The tool failed. Error {id}.");
            errorCode = AgentErrorCodes.ToolFailed;
        }

        var completed = time.GetUtcNow();
        await journal.RecordResultAsync(run.Tenant, run.Id, execution.Index, call.CallId,
            new ToolResultRecord { Succeeded = errorCode is null, Result = result, ErrorCode = errorCode, CompletedAt = completed },
            Audit(call, attempt, errorCode, completed), ct);
        if (execution.Events is { } done)
        {
            await done.ToolCompletedAsync(execution.Index, call, errorCode is null ? ToolCallOutcome.Succeeded : ToolCallOutcome.Failed, time.GetElapsedTime(started), errorCode, ct);
        }

        // A tool marked to end the run on failure ends it with tool.failed (design 04, section 6; design 06, section 4). The step is committed
        // with the end when this was its last call, so every call is settled; otherwise the calls after it do not run.
        if (errorCode is not null && execution.Agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Tool, StringComparison.Ordinal)) is { Descriptor.ErrorsEndRun: true })
        {
            execution.EndRun(RunBudget.Failed(RunEndReason.ToolFailed, AgentErrorCodes.ToolFailed,
                $"The tool '{call.Tool}', marked to end the run when it fails, failed in step {execution.Index}."), commits: last);
        }

        return result;
    }

    // What the tool learns of its call (design 04, section 5.7; WP-2.1): from the run's record and the step, never from an ambient value. The
    // user is the run's, by its identifier: a run keeps no claims of the request (STATUS.md, section 4).
    private ToolContext ToolContextOf(FunctionInvocationContext context, ToolCallView call, int attempt, CancellationToken ct)
    {
        var run = execution.Run;
        var services = context.Arguments.Services ?? execution.Services ?? EmptyServices.Instance;
        return new ToolContext
        {
            Tenant = run.Tenant,
            User = run.User is { } user ? new RunPrincipal(user) : null,
            Session = run.Session,
            Run = run.Id,
            Agent = execution.Agent.Name,
            Step = execution.Index,
            CallId = call.CallId,
            Attempt = attempt,
            DryRun = run.DryRun,
            Logger = logger,
            Services = services,
            Cancellation = ct,
        };
    }

    // A denial is a result the model reads, and the run goes on, unless the tool is marked to end the run when it fails (design 06, section 3;
    // WP-2.2): then the run ends with tool.failed's reason and the denial's code, and no later call of the step runs.
    private void EndRunOnDenial(FunctionInvocationContext context, ToolCallView call, bool last)
    {
        if (execution.Agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Tool, StringComparison.Ordinal)) is not { Descriptor.ErrorsEndRun: true })
        {
            return;
        }

        execution.EndRun(RunBudget.Failed(RunEndReason.ToolFailed, DenialResult.CodeOf(call.VerdictReason) ?? AgentErrorCodes.PolicyDenied,
            $"The call of the tool '{call.Tool}', marked to end the run when it fails, was denied in step {execution.Index}."), commits: last);
        context.Terminate = true;
    }

    private IReadOnlyList<string>? EditErrors(ToolCallView call) =>
        call.EffectiveArguments is { } effective && execution.Agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Tool, StringComparison.Ordinal)) is { } binding
        && JsonSchemaChecker.Check(binding.Descriptor.ParameterSchema, effective) is { Count: > 0 } errors
            ? errors
            : null;

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }

    private AuditRecordDraft Audit(ToolCallView call, int attempt, string? errorCode, DateTimeOffset at)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["step"] = execution.Index.ToString(CultureInfo.InvariantCulture),
            ["call_id"] = call.CallId,
            ["attempt"] = attempt.ToString(CultureInfo.InvariantCulture),
            ["risk"] = call.Risk.ToString(),
            ["arguments_sha256"] = call.ArgumentsSha256,
        };
        if (errorCode is not null)
        {
            details["error_code"] = errorCode;
        }

        return new AuditRecordDraft
        {
            ActorKind = "agent",
            ActorId = execution.Agent.Name,
            Action = "tool.call",
            TargetKind = "tool",
            TargetId = call.Tool,
            Outcome = errorCode is null ? "succeeded" : "failed",
            Run = execution.Run.Id,
            Details = details,
            At = at,
        };
    }

    // The arguments an approver edited, or a stage of screening changed, replace the model's (design 08, section 4.1); EditErrors checks them.
    private static AIFunctionArguments Edited(JsonElement edited, AIFunctionArguments original)
    {
        var values = edited.ValueKind == JsonValueKind.Object
            ? edited.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal)
            : [];
        return new AIFunctionArguments(values) { Context = original.Context, Services = original.Services };
    }

    // A result is recorded as JSON and returned as the same JSON, so that a replayed call gives the model what the first gave it.
    internal static JsonElement ToJson(object? value) => value switch
    {
        null => Null,
        JsonElement element => element.Clone(),
        _ => JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions.GetTypeInfo(value.GetType())),
    };

    private static JsonElement Text(string text) => JsonSerializer.SerializeToElement(text, AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());
}
