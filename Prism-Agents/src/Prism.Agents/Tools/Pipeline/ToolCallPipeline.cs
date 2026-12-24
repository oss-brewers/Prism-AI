using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tools.Results;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>The tool pipeline (design 06, sections 2 and 11; plan 03, exit criterion 1), and the one place where a tool's function is invoked:
/// an architecture rule holds every other type of the source projects away from <see cref="AIFunction.InvokeAsync"/>. A call of the model
/// reaches <see cref="InvokeFunctionAsync"/> through the step's invoker, after screening allowed it and the journal marked it started where it
/// can change state (<see cref="ToolExecutor"/>). A call from another origin enters through <see cref="InvokeAsync"/>, which screens it with the
/// same stages, its origin given to the origin policy, executes it with the same invocation, and records it with its origin in the audit
/// trail. Either way the call's <see cref="ToolContext"/> is bound into the arguments' context, where a <see cref="ToolContext"/> parameter is
/// filled from (design 04, section 5.7), so that no static or async-local is needed, and a provider's tool is resolved to the function the
/// provider creates for the run.</summary>
/// <param name="services">The host's services.</param>
internal sealed class ToolCallPipeline(IServiceProvider services) : IToolCallPipeline
{
    /// <inheritdoc />
    public async ValueTask<ToolResult> InvokeAsync(ToolCallRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CallId);
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<ToolCallPipeline>() ?? (ILogger)NullLogger.Instance;
        var run = await services.GetRequiredService<IRunStore>().GetAsync(request.Tenant, request.Run, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant has no run '{request.Run}'."));
        var arguments = request.Arguments.ValueKind == JsonValueKind.Undefined ? JsonElement.Parse("{}") : request.Arguments.Clone();
        if (run.IsTerminal)
        {
            return await RecordAsync(run, request, null, arguments, "deny", Denied(AgentErrorCodes.RunAlreadyEnded, $"The run has ended; the call of '{request.Tool}' did not run."), time, ct);
        }

        var resolution = await new RunAgentResolver(services.GetRequiredService<IAgentCatalog>()).ResolveAsync(run, ct);
        if (resolution.Agent?.Definition is not { } agent)
        {
            return await RecordAsync(run, request, null, arguments, "deny",
                Denied(resolution.Error?.Code ?? AgentErrorCodes.ToolNotAvailable, $"The run's agent cannot be found; the call of '{request.Tool}' did not run."), time, ct);
        }

        var binding = agent.Tools.FirstOrDefault(t => string.Equals(t.Name, request.Tool, StringComparison.Ordinal));
        var seams = ToolScreeningSeams.Of(services);
        var (verdict, effective) = await new ToolCallScreener(seams.Stages(), seams.StageTimeout, time, logger).ScreenAsync(new ToolScreeningCall
        {
            Run = run,
            Agent = agent,
            Step = request.Step,
            CallId = request.CallId,
            Tool = request.Tool,
            Binding = binding,
            ModelArguments = arguments,
            Arguments = arguments,
            Origin = request.Origin,
            Services = services,
        }, ct);
        switch (verdict)
        {
            case ToolVerdict.Allow when binding is not null:
                var executor = new ToolExecutor(services, time, logger);
                var context = ToolExecutor.ContextOf(run, agent.Name, request.Step, request.CallId, 1, services, logger, ct);
                var executed = await executor.RunAsync(context, binding, binding.Function, Arguments(effective, services), ct);
                return await RecordAsync(run, request, agent.Name, arguments, "allow", new ToolResult
                {
                    Outcome = executed.Succeeded ? ToolCallOutcome.Succeeded : ToolCallOutcome.Failed,
                    Content = executed.Content,
                    ErrorCode = executed.ErrorCode,
                    Truncated = executed.Truncated,
                    ResultFile = executed.ResultFile,
                }, time, ct);
            case ToolVerdict.Invalid invalid:
                return await RecordAsync(run, request, agent.Name, arguments, "deny", Denied(AgentErrorCodes.ToolArgumentsInvalid, DenialResult.Text(request.Tool, invalid.Errors), raw: true), time, ct);
            case ToolVerdict.Deny deny:
                return await RecordAsync(run, request, agent.Name, arguments, "deny", Denied(deny.Code, DenialResult.Text(deny), raw: true), time, ct);
            case ToolVerdict.NeedsApproval:
                // A call that does not come from the model cannot park the run while its caller waits (design 10, section 12): it is refused,
                // and the model can make the call itself, where it can wait.
                return await RecordAsync(run, request, agent.Name, arguments, "approval", Denied(AgentErrorCodes.ToolApprovalUnavailable,
                    $"The call of '{request.Tool}' needs approval, which a call from {request.Origin.ToString().ToLowerInvariant()} code cannot wait for; it did not run."), time, ct);
            case ToolVerdict.NeedsInput:
                return await RecordAsync(run, request, agent.Name, arguments, "deny", Denied(AgentErrorCodes.PolicyUnavailable,
                    $"The call of '{request.Tool}' asks the user a question, which a call from {request.Origin.ToString().ToLowerInvariant()} code cannot ask; it did not run."), time, ct);
            default:
                return await RecordAsync(run, request, agent.Name, arguments, "deny", Denied(AgentErrorCodes.ToolNotAvailable, $"The tool '{request.Tool}' does not exist."), time, ct);
        }
    }

    /// <summary>Invokes a tool's function for an allowed call: the one call of <see cref="AIFunction.InvokeAsync"/> in the source projects.</summary>
    /// <param name="function">The function the agent's definition holds for the tool.</param>
    /// <param name="arguments">The arguments the call runs with.</param>
    /// <param name="context">The call's context.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>What the function returned.</returns>
    public static async ValueTask<object?> InvokeFunctionAsync(AIFunction function, AIFunctionArguments arguments, ToolContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        var target = function is ProvidedToolFunction provided ? await ResolveAsync(provided, context, ct) : function;
        return await target.InvokeAsync(Bind(arguments, context), ct);
    }

    /// <summary>The arguments of a call with its context bound: the model's values, and the context under <c>typeof(ToolContext)</c>. A value
    /// of the model's can never stand in for the context, which is not an argument.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="context">The context.</param>
    /// <returns>A copy of the arguments, with the context.</returns>
    public static AIFunctionArguments Bind(AIFunctionArguments arguments, ToolContext context)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        var bag = arguments.Context is { } existing ? new Dictionary<object, object?>(existing) : [];
        bag[typeof(ToolContext)] = context;
        return new AIFunctionArguments(arguments, StringComparer.Ordinal) { Services = arguments.Services ?? context.Services, Context = bag };
    }

    // A provider creates its functions for a run (design 06, section 1); one it did not create for the tool is a failure of the call.
    private static async ValueTask<AIFunction> ResolveAsync(ProvidedToolFunction provided, ToolContext context, CancellationToken ct)
    {
        var created = await provided.Provider.CreateToolsAsync(new ToolActivationContext(context.Tenant, context.Run, context.Agent, context.User, context.Services), ct);
        return ToolRegistry.Match(created ?? [], provided.Name) is { } function && function is not ProvidedToolFunction
            ? function
            : throw new InvalidOperationException($"The tool provider '{provided.Provider.Name}' did not create the tool '{provided.Name}' that it describes.");
    }

    private static AIFunctionArguments Arguments(JsonElement arguments, IServiceProvider services) =>
        new(arguments.ValueKind == JsonValueKind.Object ? arguments.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal) : [])
        {
            Services = services,
        };

    private static ToolResult Denied(string code, string reason, bool raw = false) => new()
    {
        Outcome = ToolCallOutcome.Denied,
        Content = ToolResultPolicy.Str(raw ? reason : DenialResult.Text(code, reason)),
        ErrorCode = code,
    };

    // A call that does not come from the model has no row in the step's journal, which keeps the calls of the model's response: it is recorded
    // in the audit trail, with its origin, its verdict and its outcome (design 06, sections 3 and 11; SEC-7), through the audit writer, which
    // names the current trace and retries; a record that cannot be written fails the call with store.unavailable (design 09, section 8.2).
    private async ValueTask<ToolResult> RecordAsync(RunRecord run, ToolCallRequest request, string? agent, JsonElement arguments, string verdict, ToolResult result,
        TimeProvider time, CancellationToken ct)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["step"] = request.Step.ToString(CultureInfo.InvariantCulture),
            ["call_id"] = request.CallId,
            ["origin"] = request.Origin.ToString(),
            ["verdict"] = verdict,
            ["arguments_sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(arguments.GetRawText()))),
        };
        if (result.ErrorCode is { } code)
        {
            details["error_code"] = code;
        }

        if (result.Truncated)
        {
            details["truncated"] = "true";
        }

        await services.GetRequiredService<IAuditWriter>().WriteAsync(run.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.Agent,
            ActorId = agent ?? run.AgentName,
            Action = AuditActions.ToolCall,
            TargetKind = "tool",
            TargetId = request.Tool,
            Outcome = result.Outcome switch
            {
                ToolCallOutcome.Succeeded => AuditOutcomes.Succeeded,
                ToolCallOutcome.Failed => AuditOutcomes.Failed,
                _ => AuditOutcomes.Denied,
            },
            Run = run.Id,
            Details = details,
            At = time.GetUtcNow(),
        }, ct);
        return result;
    }
}
