using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Guardrails;

/// <summary>Where a run's guardrails come from and where their verdicts go (design 06, section 9): the deployment's, registered for every agent
/// with <c>AddGuardrail</c>, run before the agent's own, each stage in registration order; every verdict that is not an allow is an audit
/// record, <c>guardrail.verdict</c> (SEC-7).</summary>
/// <remarks>The audit record is written to the tenant's chain through the audit writer of WP-3.8 (<see cref="IAuditWriter"/>), naming the
/// guardrail, the stage, the verdict and what was judged, never the content. A record that cannot be written stops what it belongs to.</remarks>
internal static class GuardrailServices
{
    /// <summary>The input guardrails of a run of the agent.</summary>
    public static IReadOnlyList<(string Id, Func<InputGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>> Check)> Input(IServiceProvider services, AgentDefinition agent) =>
        [.. services.GetServices<IInputGuardrail>().Concat(agent.Guardrails.Input).Select(g => (g.Id, (Func<InputGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>>)g.CheckAsync))];

    /// <summary>The tool-call guardrails of a run of the agent.</summary>
    public static IReadOnlyList<(string Id, Func<ToolCallGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>> Check)> ToolCalls(IServiceProvider services, AgentDefinition agent) =>
        [.. services.GetServices<IToolCallGuardrail>().Concat(agent.Guardrails.ToolCalls).Select(g => (g.Id, (Func<ToolCallGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>>)g.CheckAsync))];

    /// <summary>The output guardrails of a run of the agent.</summary>
    public static IReadOnlyList<(string Id, Func<OutputGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>> Check)> Output(IServiceProvider services, AgentDefinition agent) =>
        [.. services.GetServices<IOutputGuardrail>().Concat(agent.Guardrails.Output).Select(g => (g.Id, (Func<OutputGuardrailContext, CancellationToken, ValueTask<GuardrailVerdict>>)g.CheckAsync))];

    /// <summary>A runner on the host's clock.</summary>
    public static GuardrailRunner Runner(IServiceProvider services, TimeSpan? timeout = null) =>
        new(services.GetService<TimeProvider>() ?? TimeProvider.System, timeout ?? GuardrailRunner.DefaultTimeout, Logger(services));

    public static ILogger Logger(IServiceProvider services) => services.GetService<ILoggerFactory>()?.CreateLogger("Prism.Agents.Guardrails") ?? NullLogger.Instance;

    /// <summary>Writes the audit record of each verdict that was not an allow.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="target">What was judged: the agent, or the tool of a call.</param>
    /// <param name="notes">The verdicts.</param>
    /// <param name="callId">The call, at the tool-call stage.</param>
    /// <param name="step">The step, where there is one.</param>
    /// <param name="ct">Cancels the writes.</param>
    /// <returns>A task that completes when the records are written, or their failure logged.</returns>
    public static async ValueTask AuditAsync(IServiceProvider services, TenantId tenant, RunId run, GuardrailStage stage, string target, IReadOnlyList<GuardrailNote> notes,
        string? callId, int? step, CancellationToken ct)
    {
        // Each verdict that is not an allow is counted (design 11, section 3; WP-8.1).
        var metrics = Diagnostics.AgentMetrics.Of(services);
        foreach (var note in notes)
        {
            metrics.GuardrailVerdict(tenant, note.Guardrail, Name(stage), note.Verdict);
        }

        if (notes.Count == 0 || services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        foreach (var note in notes)
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["stage"] = Name(stage),
                ["verdict"] = note.Verdict,
                ["target"] = target,
            };
            if (note.Failed)
            {
                details["error_code"] = note.Code;
            }

            if (callId is not null)
            {
                details["call_id"] = callId;
            }

            if (step is { } index)
            {
                details["step"] = index.ToString(CultureInfo.InvariantCulture);
            }

            // A record that cannot be written stops what it belongs to (design 09, section 8.2): screening denies the call, admission refuses the
            // run, and the output is not released.
            await audit.WriteAsync(tenant, new AuditRecordDraft
            {
                ActorKind = AuditActorKinds.System,
                ActorId = "guardrails",
                Action = AuditActions.GuardrailVerdict,
                TargetKind = "guardrail",
                TargetId = note.Guardrail,
                Outcome = note.Verdict == "change" ? AuditOutcomes.Succeeded : AuditOutcomes.Denied,
                Run = run,
                Details = details,
                At = time.GetUtcNow(),
            }, ct);
        }
    }

    /// <summary>The stage's name in an audit record and an event: <c>input</c>, <c>tool_call</c> or <c>output</c>.</summary>
    public static string Name(GuardrailStage stage) => stage switch
    {
        GuardrailStage.Input => "input",
        GuardrailStage.ToolCall => "tool_call",
        _ => "output",
    };
}
