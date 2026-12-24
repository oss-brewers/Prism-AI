using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Approvals;
using Prism.Agents.Storage;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>Screens the calls of a step's response and writes what screening decided into the records that T1 stores with the response
/// (design 04, sections 5.3 and 5.4; design 06, sections 2 and 3): each call's verdict, its reason, and the arguments it runs with where a stage
/// changed them. The calls are screened in the order the model gave. Because the records are durable before anything executes, a replayed
/// step reads the verdicts and never screens a decided call again.</summary>
/// <remarks>The journal keeps four verdicts (design 02, section 4.5; the fourth, input, added by WP-4.10): <c>Invalid</c> and <c>Deny</c> are written as a denial whose reason is
/// the text the model reads (<see cref="DenialResult"/>, with the code), and <c>NeedsApproval</c> as a call that waits, under the request id
/// <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>. <c>NeedsInput</c> is written as a call that waits for the user's answer under the same
/// form of request id (WP-4.10).</remarks>
internal sealed class ScreeningJournal(IServiceProvider services, TimeProvider time, ILogger logger)
{
    /// <summary>The records of T1 for the calls of a response.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="response">The model's response.</param>
    /// <param name="offered">The tools the step offered, by name; every tool of the agent when null.</param>
    /// <param name="ct">Cancels the screening.</param>
    /// <returns>The records, in the order of the response.</returns>
    public async ValueTask<IReadOnlyList<ToolCallRecord>> ScreenAsync(RunRecord run, AgentDefinition agent, int step, ChatResponse response, IReadOnlySet<string>? offered,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(response);
        var seams = ToolScreeningSeams.Of(services);

        // A request expires from the moment its call is screened, at the rule's expiry or the deployment's default (design 08, section 4.4).
        var screenedAt = time.GetUtcNow();
        var defaultExpiry = services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Approvals.DefaultExpiry ?? TimeSpan.FromHours(24);
        var screener = new ToolCallScreener(seams.Stages(), seams.StageTimeout, time, logger);
        var records = new List<ToolCallRecord>();
        foreach (var call in Calls(response))
        {
            var arguments = Arguments(call);
            var binding = agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Name, StringComparison.Ordinal));
            var (verdict, effective) = await screener.ScreenAsync(new ToolScreeningCall
            {
                Run = run,
                Agent = agent,
                Step = step,
                CallId = call.CallId,
                Ordinal = records.Count,
                Tool = call.Name,
                Binding = binding,
                ModelArguments = arguments,
                Arguments = arguments,
                Origin = ToolCallOrigin.Model,
                Offered = offered,
                Services = services,
            }, ct);
            records.Add(Record(run.Id, step, call, records.Count, binding, arguments, effective, verdict, screenedAt, defaultExpiry));
        }

        return records;
    }

    /// <summary>The record of one screened call.</summary>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="call">The call.</param>
    /// <param name="ordinal">Its place in the response.</param>
    /// <param name="binding">The agent's tool, where it has one.</param>
    /// <param name="arguments">The model's arguments.</param>
    /// <param name="effective">The arguments as screening left them.</param>
    /// <param name="verdict">The verdict.</param>
    /// <param name="screenedAt">When the call was screened, from which a request expires.</param>
    /// <param name="defaultExpiry">How long a request waits when its rule sets no expiry; 24 hours when null.</param>
    /// <returns>The record.</returns>
    public static ToolCallRecord Record(RunId run, int step, FunctionCallContent call, int ordinal, ToolBinding? binding, JsonElement arguments, JsonElement effective,
        ToolVerdict verdict, DateTimeOffset screenedAt = default, TimeSpan? defaultExpiry = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(verdict);
        var record = new ToolCallRecord
        {
            CallId = call.CallId,
            Ordinal = ordinal,
            Tool = call.Name,

            // A tool the agent does not have is recorded at the highest class: nothing about it is known.
            Risk = binding?.Descriptor.Risk ?? ToolRisk.Destructive,
            Origin = ToolCallOrigin.Model,
            Arguments = arguments,
        };
        var changed = JsonElement.DeepEquals(arguments, effective) ? (JsonElement?)null : effective;
        return verdict switch
        {
            ToolVerdict.Allow => record with { Verdict = StoredVerdict.Allow, EffectiveArguments = changed },
            ToolVerdict.Invalid invalid => record with { Verdict = StoredVerdict.Deny, VerdictReason = DenialResult.Text(call.Name, invalid.Errors) },
            ToolVerdict.Deny deny => record with { Verdict = StoredVerdict.Deny, VerdictReason = DenialResult.Text(deny) },
            ToolVerdict.NeedsApproval approval => record with
            {
                Verdict = StoredVerdict.Approval,
                VerdictReason = approval.Request.Reason,
                ApprovalRef = RequestId(run, step, call.CallId),
                EffectiveArguments = changed,
                Approval = Terms(call.Name, approval.Request, screenedAt, defaultExpiry ?? TimeSpan.FromHours(24)),
            },
            // A question to the user waits for its answer under its request id, as an approval waits for its decision (WP-4.10). The question
            // and the schema of its answer are the call's arguments: nothing of them is copied beside it.
            ToolVerdict.NeedsInput => record with
            {
                Verdict = StoredVerdict.Input,
                ApprovalRef = RequestId(run, step, call.CallId),
                EffectiveArguments = changed,
            },
            _ => record with
            {
                Verdict = StoredVerdict.Deny,
                VerdictReason = DenialResult.Text(AgentErrorCodes.PolicyUnavailable, $"Screening gave the call of '{call.Name}' a verdict the journal does not keep; it did not run."),
            },
        };
    }

    // What the journal keeps of a request (WP-4.6): the subject, the rule, the approver rules with the expiry resolved, the moment it expires and
    // why; no argument.
    private static ApprovalTerms Terms(string tool, ApprovalNeed need, DateTimeOffset screenedAt, TimeSpan defaultExpiry)
    {
        var expiresAfter = need.Approvers.ExpiresAfter ?? defaultExpiry;
        return new ApprovalTerms
        {
            Subject = "tool:" + tool,
            Rule = need.Rule,
            Approvers = need.Approvers with { ExpiresAfter = expiresAfter },
            ExpiresAt = screenedAt + expiresAfter,
            Reason = need.Reason,
        };
    }

    /// <summary>The request of a call that waits: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, stable across a resume.</summary>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="callId">The call.</param>
    /// <returns>The request's identifier.</returns>
    public static string RequestId(RunId run, int step, string callId) => $"{run}/{step}/{callId}";

    /// <summary>The calls a response requested, in order. A call marked <see cref="FunctionCallContent.InformationalOnly"/> is not one: the
    /// function-invoking client never hands it to the pipeline, so it would stay in the journal without an outcome, and a step with such a call
    /// could never be committed (design 04, section 5.6).</summary>
    /// <param name="response">The response.</param>
    /// <returns>The calls.</returns>
    public static IEnumerable<FunctionCallContent> Calls(ChatResponse response) =>
        response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Where(c => !c.InformationalOnly);

    /// <summary>A call's arguments as JSON, as the model gave them.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The arguments: an object.</returns>
    public static JsonElement Arguments(FunctionCallContent call) =>
        JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>(), AIJsonUtilities.DefaultOptions.GetTypeInfo<IDictionary<string, object?>>());
}
