using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.Logging;
using Prism.Agents.Hosting;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The checkpoint store as the run graphs of this process see it (design 08, section 3.4; STA-9; plan 05, WP-4.2 and WP-4.13): every
/// checkpoint is written in an envelope that holds a SHA-256 of its payload, which is verified when it is read, whatever store Prism AI Workflow
/// keeps it in. A checkpoint that cannot be read (the store cannot decode it, it is not a checkpoint, or it fails its integrity check) is
/// reported, and the previous checkpoint of the instance is read in its place: an earlier checkpoint is always consistent with the journal, which
/// is the authority for progress, so the steps committed after it are replayed as committed and none is run again. When the previous one cannot
/// be read either, or there is none, the instance is dead-stopped with <c>checkpoint.corrupt</c>, which ends the run as <c>HostFailed</c> with
/// that error (<see cref="RunStatusMapper"/>); it is never retried, so it does not loop.</summary>
/// <remarks>A checkpoint written without the envelope, by a process without this decorator, is read as it is, without the integrity check, as
/// long as it is a JSON object, as every checkpoint of Agent Framework is.</remarks>
internal sealed class CorruptCheckpointHandler(ICheckpointStore<JsonElement> inner, ILogger<CorruptCheckpointHandler>? logger = null) : ICheckpointStore<JsonElement>
{
    /// <summary>The envelope's marker, holding its format.</summary>
    public const string EnvelopeProperty = "prismAgentsCheckpoint";

    /// <summary>The envelope's hash of the payload, in lower-case hexadecimal.</summary>
    public const string HashProperty = "sha256";

    /// <summary>The envelope's payload: the checkpoint of Agent Framework.</summary>
    public const string PayloadProperty = "payload";

    private const int EnvelopeFormat = 1;

    public async ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null) =>
        await inner.CreateCheckpointAsync(sessionId, Seal(value), parent).ConfigureAwait(false);

    public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) => inner.RetrieveIndexAsync(sessionId, withParent);

    public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var (payload, problem) = await TryReadAsync(sessionId, key).ConfigureAwait(false);
        if (problem is null)
        {
            return payload;
        }

        // The previous checkpoint of the instance, in the store's order (oldest first, as Agent Framework requires of it).
        var index = (await inner.RetrieveIndexAsync(sessionId).ConfigureAwait(false)).ToList();
        var at = index.FindIndex(c => string.Equals(c.CheckpointId, key.CheckpointId, StringComparison.Ordinal));
        var previous = at > 0 ? index[at - 1] : null;
        if (previous is not null)
        {
            var (earlier, earlierProblem) = await TryReadAsync(sessionId, previous).ConfigureAwait(false);
            if (earlierProblem is null)
            {
                logger?.LogWarning("The checkpoint {Checkpoint} of the instance {Instance} cannot be read ({Problem}); the instance resumes from the previous checkpoint {Previous}, and the journal replays the steps committed since.",
                    key.CheckpointId, sessionId, problem, previous.CheckpointId);
                return earlier;
            }

            problem += $"; the previous checkpoint '{previous.CheckpointId}' cannot be read either ({earlierProblem})";
        }
        else
        {
            problem += "; there is no previous checkpoint to resume from";
        }

        var message = $"{AgentErrorCodes.CheckpointCorrupt}: the checkpoint '{key.CheckpointId}' of the instance '{sessionId}' cannot be read ({problem}). The run ends and is never resumed from it.";
        logger?.LogError("{Message}", message);
        throw new WorkflowDeadStopException(message, AgentErrorCodes.CheckpointCorrupt);
    }

    /// <summary>The envelope of a payload.</summary>
    internal static JsonElement Seal(JsonElement payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber(EnvelopeProperty, EnvelopeFormat);
            writer.WriteString(HashProperty, Hash(bytes));
            writer.WritePropertyName(PayloadProperty);
            writer.WriteRawValue(bytes, skipInputValidation: true);
            writer.WriteEndObject();
        }

        return JsonElement.Parse(buffer.ToArray());
    }

    /// <summary>The payload of what a store returned, or why it is not a checkpoint.</summary>
    internal static (JsonElement Payload, string? Problem) Open(JsonElement stored)
    {
        if (stored.ValueKind != JsonValueKind.Object)
        {
            return (default, $"it is a JSON {stored.ValueKind.ToString().ToLowerInvariant()}, not a checkpoint");
        }

        if (!stored.TryGetProperty(EnvelopeProperty, out var format))
        {
            // Written by a process without this decorator: read as it is.
            return (stored, null);
        }

        if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version != EnvelopeFormat)
        {
            return (default, $"its envelope is of format {format}, not {EnvelopeFormat}");
        }

        if (!stored.TryGetProperty(PayloadProperty, out var payload) || payload.ValueKind != JsonValueKind.Object
            || !stored.TryGetProperty(HashProperty, out var hash) || hash.ValueKind != JsonValueKind.String)
        {
            return (default, "its envelope has no payload or no hash");
        }

        return string.Equals(hash.GetString(), Hash(JsonSerializer.SerializeToUtf8Bytes(payload)), StringComparison.Ordinal)
            ? (payload, null)
            : (default, "it fails its integrity check: the payload's SHA-256 is not the one written with it");
    }

    private async ValueTask<(JsonElement Payload, string? Problem)> TryReadAsync(string sessionId, CheckpointInfo key)
    {
        JsonElement stored;
        try
        {
            stored = await inner.RetrieveCheckpointAsync(sessionId, key).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            return (default, $"the store cannot decode it: {e.GetType().Name}: {e.Message}");
        }

        return Open(stored);
    }

    // What a store throws for a checkpoint it holds but cannot give back: bytes that do not decode, or one that is gone. A failure to reach the
    // store is not among them; Prism AI Workflow retries it.
    private static bool IsUnreadable(Exception e) =>
        e is JsonException or InvalidDataException or FormatException or DecoderFallbackException or KeyNotFoundException;

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
