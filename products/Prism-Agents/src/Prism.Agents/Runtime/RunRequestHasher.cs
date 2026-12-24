using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Runtime;

/// <summary>The hash of a start request that an idempotency key is bound to (design 04, section 4; AGT-14): the agent and the version asked
/// for, the input, the session, the run, the parameters, the limits, the mode, the dry run and the user. A retried start with the same key and
/// another hash is refused, because a run that answers a different question would be worse than an error. The caller, the user's tokens and
/// the host's metadata are not in it: a retry may carry a fresh token.</summary>
internal static class RunRequestHasher
{
    public static string Compute(RunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("agent", request.Agent);
            w.WriteString("agent_version", request.AgentVersion);
            w.WriteStartArray("input");
            var info = AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatMessage>();
            foreach (var message in request.Input)
            {
                JsonSerializer.Serialize(w, message, info);
            }

            w.WriteEndArray();
            w.WriteString("session", request.Session?.Value);
            w.WriteString("run", request.Run?.Value);
            w.WriteString("user", request.User?.Id.Value);
            w.WriteString("mode", request.Mode.ToString());
            w.WriteBoolean("dry_run", request.DryRun);
            if (request.Parameters is { } p)
            {
                w.WriteStartObject("parameters");
                w.WriteString("temperature", p.Temperature?.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("top_p", p.TopP?.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("max_output_tokens", p.MaxOutputTokens?.ToString(System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("seed", p.Seed?.ToString(System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("reasoning_effort", p.ReasoningEffort);
                w.WriteString("stop_sequences", p.StopSequences is null ? null : string.Join('\u001f', p.StopSequences));
                w.WriteStartObject("additional");
                foreach (var (name, value) in p.Additional.OrderBy(a => a.Key, StringComparer.Ordinal))
                {
                    w.WritePropertyName(name);
                    value.WriteTo(w);
                }

                w.WriteEndObject();
                w.WriteEndObject();
            }

            if (request.Limits is { } l)
            {
                w.WriteString("limits", string.Join(',', l.MaxSteps, l.MaxTokens, l.MaxCost?.ToString(System.Globalization.CultureInfo.InvariantCulture), l.MaxActiveTime.Ticks,
                    l.MaxToolCallsPerStep, l.MaxParallelToolCalls, l.MaxDepth, l.MaxAgents, l.RepeatedCallLimit, l.MaxOutputRepairs));
            }

            w.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }
}
