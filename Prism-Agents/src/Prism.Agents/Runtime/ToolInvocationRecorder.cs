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
/// is recorded and told to the model as "the tool failed", never with the exception's message. Since WP-2.3 it is the function-invoking
/// client's door to the tool pipeline: screening decided at T1 (WP-2.2), and a call that runs is executed by <see cref="ToolExecutor"/>, with
/// the concurrency gate, timeouts, retries, error mapping and the result's limit and masking (WP-2.4).</summary>
internal sealed class ToolInvocationRecorder(StepExecution execution, TimeProvider time, ILogger logger)
{
    /// <summary>What the pipeline returns for a call while the step waits. It never reaches history, an event or the model: the stepper
    /// discards the step's messages and commits nothing (design 04, section 5.5).</summary>
    internal static readonly JsonElement WaitMarker = JsonSerializer.SerializeToElement("prism.step-waits", AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());

    private static readonly JsonElement Null = JsonElement.Parse("null");

    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, CancellationToken ct)
    {
        var last = context.FunctionCallIndex >= context.FunctionCount - 1;
        if (Diagnostics.AgentSpans.CurrentToolSpan() is { } span)
        {
            // The function-invoking client's span of the call names the run, as every span of the source does (SUITE-OBS-2; WP-8.1).
            Diagnostics.AgentSpans.TagRun(span, execution.Run);
            span.SetTag(Diagnostics.PrismAgentsTelemetryNames.Attributes.Step, execution.Index);
        }

        if (last)
        {
            context.Terminate = true;
        }

        try
        {
            execution.ThrowIfFaulted();
            return await InvokeCoreAsync(context, last, ct);
        }
        catch (Orchestration.ChildRunWaitsException waits)
        {
            // The call's child run waits (WP-7.2): the step waits with the child's requests, as for a decision of its own, and nothing more
            // of the step executes; the call has no result, and runs again when the step is entered again.
            context.Terminate = true;
            execution.MarkWaiting(waits.Requests);
            return WaitMarker;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A write of the journal failed, the step's own or its child run's: nothing more of the step executes, and the stepper throws it
            // again (probe B8).
            context.Terminate = true;
            execution.Fail(e is Orchestration.ChildRunFaultException { InnerException: { } inner } ? inner : e);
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

                if (execution.DecidedHere.Contains(call.CallId))
                {
                    Diagnostics.ToolCallTelemetry.Settled(execution.Run, execution.Agent.Name, call, Diagnostics.ToolCallTelemetry.Rejected, null, null, null);
                }

                return Text(Approvals.ApprovalTexts.Rejection(call));
            default:
                // Calls handed at once run side by side only where their tools are parallel-safe; any other runs alone, in order (WP-1.11).
                var result = await execution.Gate(step).RunAsync(call.CallId, () => ExecuteAsync(context, call, last, ct), ct);

                // A tool may set Terminate itself; the step still ends after the calls of its response, every one of them settled, so that it
                // can be committed (design 02, section 6). A failed tool that ends the run ends the step at once.
                context.Terminate = last || execution.Ending is not null;
                return result;
        }
    }

    // The execution phase of the pipeline (WP-2.3): the gate, T3, the invocation under its limit and retry, the result's limit and masking, T4.
    private ValueTask<JsonElement> ExecuteAsync(FunctionInvocationContext context, ToolCallView call, bool last, CancellationToken ct) =>
        new ToolExecutor(execution.Services ?? EmptyServices.Instance, time, logger).ExecuteAsync(execution, call, context.Function, context.Arguments, last, ct);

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

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }

    private static JsonElement Text(string text) => JsonSerializer.SerializeToElement(text, AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());
}
