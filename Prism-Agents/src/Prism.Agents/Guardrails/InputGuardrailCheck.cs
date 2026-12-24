using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Guardrails;

/// <summary>The input guardrails (design 06, section 9; SEC-1), checked at admission, before the run, its session and its input are written and
/// so before any model call: a change replaces the input that is stored and that the model reads; a block refuses the run with
/// <c>guardrail.blocked</c>, or <c>guardrail.unavailable</c> when a guardrail failed or did not answer in time, and nothing of the input is
/// kept. An escalation of the input to a person is not supported yet, and blocks (fail closed).</summary>
internal static class InputGuardrailCheck
{
    /// <summary>The input the run starts with, after its guardrails.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run being admitted.</param>
    /// <param name="agent">The agent's definition.</param>
    /// <param name="input">The input of the request.</param>
    /// <param name="user">The user the run acts for.</param>
    /// <param name="ct">Cancels the checks.</param>
    /// <returns>The input, changed where a guardrail changed it.</returns>
    /// <exception cref="RunRefusedException"><c>guardrail.blocked</c>; <c>guardrail.unavailable</c>.</exception>
    public static async ValueTask<IReadOnlyList<ChatMessage>> ApplyAsync(IServiceProvider services, TenantId tenant, RunId run, AgentDefinition agent,
        IReadOnlyList<ChatMessage> input, RunPrincipal? user, CancellationToken ct)
    {
        var guardrails = GuardrailServices.Input(services, agent);
        if (guardrails.Count == 0)
        {
            return input;
        }

        var outcome = await GuardrailServices.Runner(services).RunAsync(GuardrailStage.Input, guardrails, new InputGuardrailContext(tenant, run, agent.Name, input, user), Replace, ct);
        await GuardrailServices.AuditAsync(services, tenant, run, GuardrailStage.Input, agent.Name, outcome.Notes, null, null, ct);
        return outcome.Stop switch
        {
            null => outcome.Context.Messages,
            { Failed: true } stop => throw new RunRefusedException(AgentErrorCatalogue.Create(stop.Code,
                $"The input of the run could not be checked by the guardrail '{stop.Guardrail}', so the run did not start.")),
            { Verdict: "escalate" } stop => throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.GuardrailBlocked,
                $"The guardrail '{stop.Guardrail}' asked for a person to review the input, which this release cannot do before a run; the run did not start: {stop.Reason}")),
            { } stop => throw new RunRefusedException(AgentErrorCatalogue.Create(stop.Code, $"The guardrail '{stop.Guardrail}' blocked the input: {stop.Reason}")),
        };
    }

    // A change of the input is its text: the input becomes one message of the user with it. A replacement that is not text blocks nothing, and
    // is taken as its JSON.
    private static InputGuardrailContext Replace(InputGuardrailContext context, JsonElement replacement) =>
        context with { Messages = [new ChatMessage(ChatRole.User, replacement.ValueKind == JsonValueKind.String ? replacement.GetString() : replacement.GetRawText())] };
}
