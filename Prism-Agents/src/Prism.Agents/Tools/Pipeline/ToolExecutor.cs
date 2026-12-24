using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tools.Results;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>What one execution of an allowed call gave (design 06, section 2).</summary>
/// <param name="Content">The result the model reads: the tool's, bounded and masked, or the safe text of its failure.</param>
/// <param name="ErrorCode">The code of a failure; null when the tool returned.</param>
/// <param name="Truncated">Whether the model reads only part of the result.</param>
/// <param name="ResultFile">The file the whole result was stored in.</param>
/// <param name="Duration">How long the execution took, the waits between attempts included.</param>
internal sealed record ToolExecutionResult(JsonElement Content, string? ErrorCode, bool Truncated, FileId? ResultFile, TimeSpan Duration)
{
    /// <summary>Whether the tool returned.</summary>
    public bool Succeeded => ErrorCode is null;
}

/// <summary>The execution phase of the tool pipeline (design 06, sections 2 and 4; TOOL-3, TOOL-4, STA-4, STA-14, STA-15). For a call of a
/// step whose verdict lets it run, in the journal's order: the concurrency gate; the start of a call that can change state (T3), which makes it
/// a new attempt; the arguments an approver edited validated again; the context bound; the function invoked under its time limit, and again
/// after a transient failure where its retry policy allows; a failure made a result with a safe message; the result masked and bounded; and the
/// result recorded with its audit record (T4), before the model reads it. A tool marked <see cref="ToolDescriptor.ErrorsEndRun"/> that fails
/// ends the run with <c>tool.failed</c>. A call from another origin takes the same invocation through <see cref="RunAsync"/>.</summary>
internal sealed class ToolExecutor(IServiceProvider services, TimeProvider time, ILogger logger)
{
    /// <summary>Executes an allowed call of a step, and records it.</summary>
    /// <param name="execution">The step's segment.</param>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <param name="function">The function the agent holds for the tool.</param>
    /// <param name="arguments">The model's arguments, with the services and context of the function-invoking client.</param>
    /// <param name="last">Whether the call is the last of its response, so that a step that ends the run with it can be committed.</param>
    /// <param name="ct">Cancels the call; a cancellation is not a failure of the tool.</param>
    /// <returns>The result the model reads.</returns>
    public async ValueTask<JsonElement> ExecuteAsync(StepExecution execution, ToolCallView call, AIFunction function, AIFunctionArguments arguments, bool last, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(arguments);
        var run = execution.Run;
        var journal = execution.Journal;
        var binding = execution.Agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Tool, StringComparison.Ordinal));

        // A dry run does not execute a tool with side effects: the model reads what would have run (design 04, section 9.5; WP-1.11).
        if (DryRunMode.Skips(run, call.Risk))
        {
            return await DryRunMode.RecordAsync(execution, call, time, ct);
        }

        await using var lease = await ConcurrencyGate.EnterAsync(services, run.Id, run.Limits.MaxParallelToolCalls, alone: binding?.Descriptor.IsParallelSafe != true, ct);
        var attempt = call.Risk == ToolRisk.ReadOnly
            ? call.Attempts + 1
            : await journal.MarkCallStartedAsync(run.Tenant, run.Id, execution.Index, call.CallId, time.GetUtcNow(), ct);
        if (execution.Events is { } events)
        {
            await events.ToolStartedAsync(execution.Index, call, attempt, ct);
        }

        var effective = call.EffectiveArguments is { } edited ? Edited(edited, arguments) : arguments;
        var context = ContextOf(execution, call, attempt, arguments.Services, ct);
        ToolExecutionResult result;

        // Arguments that an approver edited, or a stage of screening changed, are validated again before the tool sees them (design 06,
        // section 4.1).
        if (call.EffectiveArguments is { } changed && binding is not null && JsonSchemaChecker.Check(binding.Descriptor.ParameterSchema, changed) is { Count: > 0 } errors)
        {
            result = new(ToolResultPolicy.Str(DenialResult.Text(call.Tool, errors)), AgentErrorCodes.ToolArgumentsInvalid, false, null, TimeSpan.Zero);
        }
        else
        {
            result = await RunAsync(context, binding, function, effective, ct);

            // The after-call hooks may replace the result, or withhold it, before it is recorded (design 04, section 8; WP-1.10).
            if (execution.Hooks is { HasToolCallHooks: true } hooks)
            {
                result = await Hooks.ToolResultHooks.ApplyAsync(hooks, execution, call, result, ct);
            }

            // The call ran with arguments an approver changed: the model reads that, and what it ran with, beside the result (design 08,
            // section 4.2). Recorded so, a replayed step reads the same.
            if (call.ArgumentsEditedByApprover && call.EffectiveArguments is { } approved)
            {
                result = result with { Content = Approvals.ApprovalTexts.Edited(approved, result.Content) };
            }
        }

        var completed = time.GetUtcNow();
        await journal.RecordResultAsync(run.Tenant, run.Id, execution.Index, call.CallId,
            new ToolResultRecord
            {
                Succeeded = result.Succeeded,
                Result = result.Content,
                ResultFile = result.ResultFile,
                Truncated = result.Truncated,
                ErrorCode = result.ErrorCode,
                CompletedAt = completed,
            },
            Audit(execution, call, attempt, result, completed), ct);
        Diagnostics.ToolCallTelemetry.Settled(run, execution.Agent.Name, call, result.Succeeded ? Diagnostics.ToolCallTelemetry.Succeeded : Diagnostics.ToolCallTelemetry.Failed,
            attempt, result.Duration, result.ErrorCode, call.EffectiveArguments ?? call.Arguments, result.Content);
        if (execution.Events is { } done)
        {
            await done.ToolCompletedAsync(execution.Index, call, result.Succeeded ? ToolCallOutcome.Succeeded : ToolCallOutcome.Failed, result.Duration, result.ErrorCode,
                result.Truncated, ct);
        }

        // A tool marked to end the run on failure ends it with tool.failed (design 04, section 6; design 06, section 4.3). The step is committed
        // with the end when this was its last call, so every call is settled; otherwise the calls after it do not run.
        if (!result.Succeeded && binding is { Descriptor.ErrorsEndRun: true })
        {
            execution.EndRun(RunBudget.Failed(RunEndReason.ToolFailed, AgentErrorCodes.ToolFailed,
                $"The tool '{call.Tool}', marked to end the run when it fails, failed in step {execution.Index}."), commits: last);
        }

        return result.Content;
    }

    /// <summary>Invokes an allowed call: under its time limit, again after a transient failure where its retry policy allows, with a failure made
    /// a result, and the result masked and bounded. Nothing is recorded here.</summary>
    /// <param name="context">The call's context; each attempt receives a copy whose cancellation is the attempt's.</param>
    /// <param name="binding">The agent's tool; the defaults of a descriptor when null.</param>
    /// <param name="function">The function.</param>
    /// <param name="arguments">The arguments the call runs with.</param>
    /// <param name="ct">Cancels the call; a cancellation is not a failure of the tool, and is thrown.</param>
    /// <returns>What the call gave.</returns>
    public async ValueTask<ToolExecutionResult> RunAsync(ToolContext context, ToolBinding? binding, AIFunction function, AIFunctionArguments arguments, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(arguments);
        var descriptor = binding?.Descriptor;
        var options = services.GetService<IOptions<PrismAgentsOptions>>()?.Value;
        var limit = ToolTimeout.For(descriptor, options?.Tools?.DefaultTimeout ?? ToolTimeout.DescriptorDefault);
        var policy = ToolRetrier.PolicyFor(descriptor);
        var started = time.GetTimestamp();
        var errorId = string.Create(CultureInfo.InvariantCulture, $"{ScreeningJournal.RequestId(context.Run, context.Step, context.CallId)}#{context.Attempt}");
        object? value;
        string? code = null;
        try
        {
            value = await ToolRetrier.RunAsync(
                (_, token) => ToolTimeout.RunAsync(attempt => ToolCallPipeline.InvokeFunctionAsync(function, arguments, With(context, attempt), attempt), limit, time, token),
                policy, time, (number, exception) => logger.LogInformation(exception, "The tool {Tool} failed transiently at attempt {Attempt} of {Attempts}; error {ErrorId}; it is retried.",
                    function.Name, number, ToolRetrier.Attempts(policy), errorId),
                ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested && exception is not Orchestration.StepSignalException)
        {
            // A child run that waits or cannot be advanced is the step's, not a failure of the call: nothing is recorded (WP-7.2).
            var failure = ToolErrorMapper.Map(exception, function.Name, errorId, logger);
            value = failure.Message;
            code = failure.Code;
        }

        var owner = new ResultOwner(context.Tenant, context.Run, context.Session, function.Name, context.CallId);
        ShapedResult shaped;
        try
        {
            shaped = await new ToolResultPolicy(services.GetService<IFileStore>(), ResultMasker.Of(services), time, logger).ApplyAsync(owner, descriptor, value, ct);
        }
        catch (AgentException refused) when (refused.Error.Code == AgentErrorCodes.RedactionFailed)
        {
            logger.LogWarning(refused, "The result of the call {CallId} of {Tool} was refused by the redactor; error {ErrorId}.", context.CallId, function.Name, errorId);
            return new(ToolResultPolicy.Str($"The result of the tool '{function.Name}' could not be checked, and it was withheld. Error {errorId}."), AgentErrorCodes.RedactionFailed,
                false, null, time.GetElapsedTime(started));
        }

        return new(shaped.Content, code, shaped.Truncated, shaped.File, time.GetElapsedTime(started));
    }

    /// <summary>A copy of a context whose cancellation is an attempt's.</summary>
    /// <param name="context">The context.</param>
    /// <param name="cancellation">The attempt's cancellation.</param>
    /// <returns>The copy.</returns>
    public static ToolContext With(ToolContext context, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ToolContext
        {
            Tenant = context.Tenant,
            User = context.User,
            Session = context.Session,
            Run = context.Run,
            Agent = context.Agent,
            Step = context.Step,
            CallId = context.CallId,
            Attempt = context.Attempt,
            DryRun = context.DryRun,
            Logger = context.Logger,
            Services = context.Services,
            Cancellation = cancellation,
        };
    }

    /// <summary>What a tool learns of a call (design 04, section 5.7; WP-2.1): from the run's record and the step, never from an ambient value.
    /// The user is the run's, by its identifier: a run keeps no claims of the request.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="callId">The call.</param>
    /// <param name="attempt">The attempt.</param>
    /// <param name="services">The services of the call, or the host's.</param>
    /// <param name="logger">The tool's logger.</param>
    /// <param name="ct">The call's cancellation.</param>
    /// <returns>The context.</returns>
    public static ToolContext ContextOf(RunRecord run, string agent, int step, string callId, int attempt, IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new ToolContext
        {
            Tenant = run.Tenant,
            User = run.User is { } user ? new RunPrincipal(user) : null,
            Session = run.Session,
            Run = run.Id,
            Agent = agent,
            Step = step,
            CallId = callId,
            Attempt = attempt,
            DryRun = run.DryRun,
            Logger = logger,
            Services = services,
            Cancellation = ct,
        };
    }

    private ToolContext ContextOf(StepExecution execution, ToolCallView call, int attempt, IServiceProvider? callServices, CancellationToken ct) =>
        ContextOf(execution.Run, execution.Agent.Name, execution.Index, call.CallId, attempt, callServices ?? execution.Services ?? services, logger, ct);

    private static AuditRecordDraft Audit(StepExecution execution, ToolCallView call, int attempt, ToolExecutionResult result, DateTimeOffset at)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["step"] = execution.Index.ToString(CultureInfo.InvariantCulture),
            ["call_id"] = call.CallId,
            ["attempt"] = attempt.ToString(CultureInfo.InvariantCulture),
            ["risk"] = call.Risk.ToString(),
            ["arguments_sha256"] = call.ArgumentsSha256,

            // The result by its hash, the one the journal stores beside it (design 09, section 8.1; SEC-13; WP-3.8).
            ["result_sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(result.Content.GetRawText()))),
        };
        if (result.ErrorCode is { } code)
        {
            details["error_code"] = code;
        }

        if (result.Truncated)
        {
            details["truncated"] = "true";
        }

        if (result.ResultFile is { } file)
        {
            details["result_file"] = file.ToString();
        }

        return new AuditRecordDraft
        {
            ActorKind = "agent",
            ActorId = execution.Agent.Name,
            Action = "tool.call",
            TargetKind = "tool",
            TargetId = call.Tool,
            Outcome = result.Succeeded ? "succeeded" : "failed",
            Run = execution.Run.Id,
            Details = details,
            At = at,
        };
    }

    // The arguments an approver edited, or a stage of screening changed, replace the model's (design 08, section 4.1).
    private static AIFunctionArguments Edited(JsonElement edited, AIFunctionArguments original)
    {
        var values = edited.ValueKind == JsonValueKind.Object
            ? edited.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal)
            : [];
        return new AIFunctionArguments(values) { Context = original.Context, Services = original.Services };
    }
}
