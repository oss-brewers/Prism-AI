using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Runtime;

/// <summary>Screens the calls of a step's response before it is recorded (design 04, section 5.3, step 4; T1): each call is given its verdict,
/// and the verdict is written with the response, so that a replayed step reads it and never evaluates the policy again (design 08,
/// section 4.1). In this phase screening is the allow-list and the agent's approval rules: a call to a tool the agent does not have is denied
/// (design 04, section 5.6), and a call that a rule covers waits for a decision. The validation of arguments, the tenant's policy, the
/// before-call hooks and the tool-call guardrails join with the tool pipeline (WP-2.2, WP-1.10, WP-2.8).</summary>
internal static class StepCallScreener
{
    /// <summary>The request of a call that waits: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, stable across a resume.</summary>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="callId">The call.</param>
    /// <returns>The request's identifier.</returns>
    public static string RequestId(RunId run, int step, string callId) => $"{run}/{step}/{callId}";

    /// <summary>The calls of a response, in order, with their verdicts.</summary>
    /// <param name="agent">The agent of the run.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="response">The model's response.</param>
    /// <returns>The records of T1.</returns>
    public static IReadOnlyList<ToolCallRecord> Screen(AgentDefinition agent, RunId run, int step, ChatResponse response)
    {
        var records = new List<ToolCallRecord>();
        foreach (var call in Calls(response))
        {
            var binding = agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Name, StringComparison.Ordinal));
            var record = new ToolCallRecord
            {
                CallId = call.CallId,
                Ordinal = records.Count,
                Tool = call.Name,
                Risk = binding?.Descriptor.Risk ?? ToolRisk.Destructive,
                Origin = ToolCallOrigin.Model,
                Arguments = Arguments(call),
            };
            if (binding is null)
            {
                record = record with { Verdict = ToolVerdict.Deny, VerdictReason = $"The agent '{agent.Name}' has no tool '{call.Name}'." };
            }
            else if (agent.Approvals.Rules.FirstOrDefault(r => r.Covers(binding.Descriptor)) is { } rule)
            {
                record = record with
                {
                    Verdict = ToolVerdict.Approval,
                    VerdictReason = $"A call of '{call.Name}' needs the approval of {string.Join(", ", rule.Approvers)}.",
                    ApprovalRef = RequestId(run, step, call.CallId),
                };
            }

            records.Add(record);
        }

        return records;
    }

    /// <summary>The calls a response requested, in order.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The calls.</returns>
    public static IEnumerable<FunctionCallContent> Calls(ChatResponse response) => response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>();

    /// <summary>A call's arguments as JSON, as the model gave them.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The arguments: an object.</returns>
    public static JsonElement Arguments(FunctionCallContent call) =>
        JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>(), AIJsonUtilities.DefaultOptions.GetTypeInfo<IDictionary<string, object?>>());
}
