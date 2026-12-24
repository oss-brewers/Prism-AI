using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Framework;

/// <summary>The framework session of a <see cref="PrismAgent"/> (design 04, section 3.1): a session of the session store, bound to its tenant, and
/// the run that rests on it waiting for an answer, if any. It holds no history of its own: each run reads the conversation from the session
/// store. It is serialised with its session, its tenant, the resting run and the framework's state bag, and a session that is restored under
/// another tenant is refused.</summary>
public sealed class PrismAgentSession : AgentSession
{
    internal PrismAgentSession(SessionId session, TenantId? tenant, AgentSessionStateBag? state = null)
        : base(state ?? new AgentSessionStateBag())
    {
        Session = session;
        Tenant = tenant;
    }

    /// <summary>The session in the session store.</summary>
    public SessionId Session { get; }

    /// <summary>The tenant the session belongs to; bound by its first run when the tenant could not be resolved at its creation.</summary>
    public TenantId? Tenant { get; internal set; }

    /// <summary>The run that rests on the session, waiting for an approval or an answer; null when none does.</summary>
    public RunId? WaitingRun { get; internal set; }

    /// <summary>The requests the resting run waits for.</summary>
    public IReadOnlyList<PendingRequest> Pending { get; internal set; } = [];

    /// <summary>The sequence of the last event of the resting run that the session has seen.</summary>
    internal long LastSequence { get; set; }

    internal JsonElement Serialize()
    {
        var node = new JsonObject
        {
            ["session"] = Session.Value,
            ["tenant"] = Tenant?.Value,
            ["waitingRun"] = WaitingRun?.Value,
            ["lastSequence"] = LastSequence,
            ["pending"] = new JsonArray([.. Pending.Select(p => (JsonNode)new JsonObject
            {
                ["requestId"] = p.RequestId,
                ["kind"] = p.Kind.ToString(),
                ["step"] = p.Step,
                ["callId"] = p.CallId,
                ["tool"] = p.Tool,
            })]),
            ["state"] = JsonNode.Parse(StateBag.Serialize().GetRawText()),
        };
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            node.WriteTo(writer);
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    internal static PrismAgentSession Deserialize(JsonElement element)
    {
        var session = new SessionId(element.GetProperty("session").GetString()!);
        TenantId? tenant = element.TryGetProperty("tenant", out var t) && t.ValueKind == JsonValueKind.String ? new TenantId(t.GetString()!) : null;
        var state = element.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Object ? AgentSessionStateBag.Deserialize(s) : null;
        var restored = new PrismAgentSession(session, tenant, state);
        if (element.TryGetProperty("waitingRun", out var run) && run.ValueKind == JsonValueKind.String)
        {
            restored.WaitingRun = new RunId(run.GetString()!);
            restored.LastSequence = element.TryGetProperty("lastSequence", out var sequence) ? sequence.GetInt64() : 0;
            restored.Pending = element.TryGetProperty("pending", out var pending)
                ? [.. pending.EnumerateArray().Select(p => new PendingRequest(p.GetProperty("requestId").GetString()!, Enum.Parse<PendingRequestKind>(p.GetProperty("kind").GetString()!))
                {
                    Step = p.TryGetProperty("step", out var step) ? step.GetInt32() : 0,
                    CallId = p.TryGetProperty("callId", out var call) && call.ValueKind == JsonValueKind.String ? call.GetString() : null,
                    Tool = p.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.String ? tool.GetString() : null,
                })]
                : [];
        }

        return restored;
    }
}
