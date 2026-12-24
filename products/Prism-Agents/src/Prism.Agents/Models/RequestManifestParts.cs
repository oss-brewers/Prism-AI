using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;

namespace Prism.Agents.Models;

/// <summary>The parts of a step's request manifest that name the agent and the parameters (design 07, section 1; design 11, section 6; OBS-6):
/// <c>agent</c>, the agent's name, its version, the hash of its configuration and of its instructions, and <c>parameters</c>, the settings of
/// the call as Prism-Agents set them on its options. With the tools (WP-2.5), the history (WP-5.2) and the context (WP-5.3) they are what
/// <c>IRunReader.ReconstructStepAsync</c> rebuilds a step from (WP-8.3).</summary>
internal static class RequestManifestParts
{
    /// <summary>The part that names the agent.</summary>
    public const string AgentPart = "agent";

    /// <summary>The part that holds the parameters.</summary>
    public const string ParametersPart = "parameters";

    /// <summary>Adds the parts of a step to its manifest.</summary>
    /// <param name="context">The run's chain context, whose manifest parts are written with the step's response.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="options">The options of the step's model call.</param>
    public static void Add(RunModelContext context, RunRecord run, AgentDefinition agent, ChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(options);
        context.ManifestParts[AgentPart] = Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("name", agent.Name);
            w.WriteString("version", string.Equals(agent.Name, run.AgentName, StringComparison.Ordinal) ? run.AgentVersion : null);
            w.WriteString("config_hash", string.Equals(agent.Name, run.AgentName, StringComparison.Ordinal) ? run.ConfigHash : null);
            w.WriteString("instructions_sha256", Sha256(options.Instructions ?? agent.Instructions));
            w.WriteEndObject();
        });
        context.ManifestParts[ParametersPart] = Parameters(options);
    }

    /// <summary>The SHA-256 of a text, in lower-case hexadecimal; that of the empty text for none.</summary>
    public static string Sha256(string? text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    /// <summary>The settings of a call as JSON: each one that is set, by its name in snake case.</summary>
    /// <param name="options">The options.</param>
    /// <returns>The parameters.</returns>
    public static JsonElement Parameters(ChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Write(w =>
        {
            w.WriteStartObject();
            Number(w, "temperature", options.Temperature);
            Number(w, "top_p", options.TopP);
            Number(w, "top_k", options.TopK);
            Number(w, "max_output_tokens", options.MaxOutputTokens);
            Number(w, "frequency_penalty", options.FrequencyPenalty);
            Number(w, "presence_penalty", options.PresencePenalty);
            Number(w, "seed", options.Seed);
            if (options.StopSequences is { Count: > 0 } stops)
            {
                w.WriteStartArray("stop_sequences");
                foreach (var stop in stops)
                {
                    w.WriteStringValue(stop);
                }

                w.WriteEndArray();
            }

            if (options.ModelId is { } model)
            {
                w.WriteString("model_id", model);
            }

            switch (options.ResponseFormat)
            {
                case ChatResponseFormatJson { Schema: { } schema } json:
                    w.WriteStartObject("response_format");
                    w.WriteString("type", "json_schema");
                    w.WriteString("name", json.SchemaName);
                    w.WritePropertyName("schema");
                    schema.WriteTo(w);
                    w.WriteEndObject();
                    break;
                case ChatResponseFormatJson:
                    w.WriteString("response_format", "json");
                    break;
                case ChatResponseFormatText:
                    w.WriteString("response_format", "text");
                    break;
            }

            if (options.ToolMode is { } mode)
            {
                w.WriteString("tool_mode", mode switch
                {
                    NoneChatToolMode => "none",
                    RequiredChatToolMode { RequiredFunctionName: { } name } => "required:" + name,
                    RequiredChatToolMode => "required",
                    _ => "auto",
                });
            }

            if (options.AllowMultipleToolCalls is { } multiple)
            {
                w.WriteBoolean("allow_multiple_tool_calls", multiple);
            }

            if (options.AdditionalProperties is { Count: > 0 } additional)
            {
                w.WriteStartObject("additional");
                foreach (var (key, value) in additional.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    switch (value)
                    {
                        case string text:
                            w.WriteString(key, text);
                            break;
                        case bool flag:
                            w.WriteBoolean(key, flag);
                            break;
                        case IFormattable number and (int or long or float or double or decimal):
                            w.WritePropertyName(key);
                            w.WriteRawValue(number.ToString(null, CultureInfo.InvariantCulture));
                            break;
                        default:
                            // A value that is not a plain one is named, not written.
                            w.WriteString(key, value?.GetType().Name);
                            break;
                    }
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        });
    }

    private static void Number(Utf8JsonWriter w, string name, float? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, v);
        }
    }

    private static void Number(Utf8JsonWriter w, string name, int? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, v);
        }
    }

    private static void Number(Utf8JsonWriter w, string name, long? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, v);
        }
    }

    private static JsonElement Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            write(w);
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }
}
