using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Runtime;

/// <summary>Screens the calls of a step's response before it is recorded (design 04, section 5.3, step 4; T1): each call is given its verdict by
/// the screening stages of the tool pipeline (design 06, section 3: the before-call hooks, the allow-list, argument validation, the tool
/// policy, the tool-call guardrails and the approval rules), and the verdict is written with the response, so that a replayed step reads it and
/// never evaluates a stage again (design 08, section 4.1). Since WP-2.2 this is the stepper's door to <see cref="ScreeningJournal"/>.</summary>
internal static class StepCallScreener
{
    /// <summary>The request of a call that waits: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, stable across a resume.</summary>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="callId">The call.</param>
    /// <returns>The request's identifier.</returns>
    public static string RequestId(RunId run, int step, string callId) => ScreeningJournal.RequestId(run, step, callId);

    /// <summary>The calls of a response, in order, with their verdicts.</summary>
    /// <param name="services">The host's services: the tenant's settings and the seams of screening.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent of the run.</param>
    /// <param name="step">The step.</param>
    /// <param name="response">The model's response.</param>
    /// <param name="offered">The tools the step offered, by name; every tool of the agent when null (WP-2.5).</param>
    /// <param name="time">The clock of the stages' time limit.</param>
    /// <param name="logger">Where a stage that failed is reported.</param>
    /// <param name="ct">Cancels the screening.</param>
    /// <returns>The records of T1.</returns>
    public static ValueTask<IReadOnlyList<ToolCallRecord>> ScreenAsync(IServiceProvider services, RunRecord run, AgentDefinition agent, int step, ChatResponse response,
        IReadOnlySet<string>? offered, TimeProvider time, ILogger logger, CancellationToken ct) =>
        new ScreeningJournal(services, time, logger).ScreenAsync(run, agent, step, response, offered, ct);

    /// <summary>The calls a response requested, in order.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The calls.</returns>
    public static IEnumerable<FunctionCallContent> Calls(ChatResponse response) => ScreeningJournal.Calls(response);

    /// <summary>A call's arguments as JSON, as the model gave them.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The arguments: an object.</returns>
    public static JsonElement Arguments(FunctionCallContent call) => ScreeningJournal.Arguments(call);
}
