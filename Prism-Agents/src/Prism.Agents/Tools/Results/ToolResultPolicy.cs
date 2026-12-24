using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools.Results;

/// <summary>A result as the model receives it and the journal records it (design 06, section 5).</summary>
/// <param name="Content">The result, as JSON.</param>
/// <param name="Truncated">Whether the model receives only part of it.</param>
/// <param name="File">The file the whole result was stored in, where it was.</param>
internal sealed record ShapedResult(JsonElement Content, bool Truncated, FileId? File);

/// <summary>The call a result belongs to, as the file store and the redactor are told.</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Session">The run's session.</param>
/// <param name="Tool">The tool.</param>
/// <param name="CallId">The call.</param>
internal sealed record ResultOwner(TenantId Tenant, RunId Run, SessionId Session, string Tool, string CallId);

/// <summary>Bounds and masks a tool's result before it is recorded and enters the history (design 06, section 5; TOOL-8, SEC-3). The result is
/// serialised to JSON by the function's own options; every credential value revealed in the process is masked in it (<see cref="ResultMasker"/>);
/// and the limit, <see cref="ToolDescriptor.MaxResultBytes"/>, counts the bytes of its serialised form. Above the limit the tool's
/// <see cref="ToolDescriptor.OnOverflow"/> decides: <see cref="ResultOverflow.Truncate"/> keeps the first three quarters and the last quarter
/// of the allowance with a line between them that says how much was left out; <see cref="ResultOverflow.Store"/> writes the whole result to the
/// file store and gives the model its start, the file and its size. A binary result is always stored and never inlined. Either way the
/// result says what was done, and the journal's flag and file record it. A result that cannot be stored is truncated; a result is never
/// unbounded.</summary>
internal sealed class ToolResultPolicy(IFileStore? files, ResultMasker masker, TimeProvider time, ILogger logger)
{
    /// <summary>The limit of a result whose tool has no descriptor: 64 KiB.</summary>
    public const int DefaultMaxBytes = 64 * 1024;

    private const string JsonMediaType = "application/json";
    private const string BinaryMediaType = "application/octet-stream";

    /// <summary>The result a call gives the model.</summary>
    /// <param name="owner">The call.</param>
    /// <param name="descriptor">The tool's descriptor; the defaults when null.</param>
    /// <param name="value">What the tool returned, or the text of its failure.</param>
    /// <param name="ct">Cancels a write to the file store.</param>
    /// <returns>The result.</returns>
    /// <exception cref="AgentException"><c>redaction.failed</c>: the redactor refused the result.</exception>
    public async ValueTask<ShapedResult> ApplyAsync(ResultOwner owner, ToolDescriptor? descriptor, object? value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (Binary(value) is { } binary)
        {
            return await StoreBinaryAsync(owner, binary.Bytes, binary.MediaType, ct);
        }

        var json = Mask(owner.Tenant, ToJson(value));
        var limit = Math.Max(1, descriptor?.MaxResultBytes ?? DefaultMaxBytes);
        var raw = json.GetRawText();
        var bytes = Encoding.UTF8.GetByteCount(raw);
        if (bytes <= limit)
        {
            return new(json, false, null);
        }

        var text = Text(json);
        if (descriptor?.OnOverflow == ResultOverflow.Store && files is not null)
        {
            try
            {
                var stored = await StoreAsync(owner, Encoding.UTF8.GetBytes(raw), JsonMediaType, ".json", ct);
                return new(Str(Head(text, limit * 3 / 4) + "\n" + stored.Overflow(limit)), true, stored.File);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The result of the call {CallId} of {Tool} in the run {Run} could not be stored; it is truncated instead.", owner.CallId, owner.Tool, owner.Run);
            }
        }

        return new(Str(Truncate(text, limit, bytes)), true, null);
    }

    /// <summary>A value as JSON, serialised by the function's options, and written compact: the same JSON on every platform and every time, so
    /// that the limit counts the same bytes and a replayed call gives the model what the first gave it.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The JSON.</returns>
    public static JsonElement ToJson(object? value) => value switch
    {
        null => JsonElement.Parse("null"),
        JsonElement element => Compact(element),
        _ => Compact(JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions.GetTypeInfo(value.GetType()))),
    };

    // The function's options may indent, with the platform's line ends; the result is recorded without either.
    private static JsonElement Compact(JsonElement element)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            element.WriteTo(writer);
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>A text as a JSON string.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The JSON.</returns>
    public static JsonElement Str(string text) => JsonSerializer.SerializeToElement(text, AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());

    /// <summary>The text of a JSON value: a string's value, or the JSON of anything else.</summary>
    /// <param name="json">The value.</param>
    /// <returns>The text.</returns>
    public static string Text(JsonElement json) => json.ValueKind == JsonValueKind.String ? json.GetString()! : json.GetRawText();

    /// <summary>A text cut to its allowance: the first three quarters and the last quarter, with the line between them that says how many bytes
    /// were left out. The allowance is scaled to the text, so that a text whose serialised form is over the limit always loses something.</summary>
    /// <param name="text">The text.</param>
    /// <param name="limit">The limit, in bytes of the serialised form.</param>
    /// <param name="serialised">The bytes of the serialised form.</param>
    /// <returns>The cut text.</returns>
    public static string Truncate(string text, int limit, int serialised)
    {
        ArgumentNullException.ThrowIfNull(text);
        var utf8 = Encoding.UTF8.GetBytes(text);
        var allowance = (int)Math.Min(utf8.Length, (long)limit * utf8.Length / Math.Max(1, serialised));
        var head = Boundary(utf8, allowance * 3 / 4);
        var tail = Boundary(utf8, utf8.Length - (allowance - allowance * 3 / 4));
        tail = Math.Max(tail, head);
        var omitted = tail - head;
        return Encoding.UTF8.GetString(utf8, 0, head)
            + string.Create(CultureInfo.InvariantCulture, $"\n[… {omitted} bytes of the result were left out: it was {serialised} bytes, over the limit of {limit} …]\n")
            + Encoding.UTF8.GetString(utf8, tail, utf8.Length - tail);
    }

    /// <summary>The start of a text, at most the bytes given, cut between two characters.</summary>
    /// <param name="text">The text.</param>
    /// <param name="bytes">The most bytes.</param>
    /// <returns>The start.</returns>
    public static string Head(string text, int bytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var utf8 = Encoding.UTF8.GetBytes(text);
        return Encoding.UTF8.GetString(utf8, 0, Boundary(utf8, Math.Min(bytes, utf8.Length)));
    }

    // The nearest position at or before the one given that does not fall inside a character: a continuation byte is 10xxxxxx.
    private static int Boundary(byte[] utf8, int position)
    {
        position = Math.Clamp(position, 0, utf8.Length);
        while (position > 0 && position < utf8.Length && (utf8[position] & 0xC0) == 0x80)
        {
            position--;
        }

        return position;
    }

    private JsonElement Mask(TenantId tenant, JsonElement json)
    {
        var text = Text(json);
        var masked = masker.Mask(tenant, text);
        if (string.Equals(masked, text, StringComparison.Ordinal))
        {
            return json;
        }

        if (json.ValueKind == JsonValueKind.String)
        {
            return Str(masked);
        }

        try
        {
            return JsonElement.Parse(masked);
        }
        catch (JsonException)
        {
            return Str(masked);
        }
    }

    private static (ReadOnlyMemory<byte> Bytes, string MediaType)? Binary(object? value) => value switch
    {
        byte[] bytes => (bytes, BinaryMediaType),
        ReadOnlyMemory<byte> memory => (memory, BinaryMediaType),
        Memory<byte> memory => (memory, BinaryMediaType),
        DataContent data => (data.Data, data.MediaType ?? BinaryMediaType),
        _ => null,
    };

    private async ValueTask<ShapedResult> StoreBinaryAsync(ResultOwner owner, ReadOnlyMemory<byte> bytes, string mediaType, CancellationToken ct)
    {
        if (files is not null)
        {
            try
            {
                var stored = await StoreAsync(owner, bytes, mediaType, ".bin", ct);
                return new(Str(stored.Binary()), false, stored.File);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The binary result of the call {CallId} of {Tool} in the run {Run} could not be stored.", owner.CallId, owner.Tool, owner.Run);
            }
        }

        return new(Str(string.Create(CultureInfo.InvariantCulture, $"[The tool returned binary content of {bytes.Length} bytes ({mediaType}), which could not be stored; it is not shown here.]")), false, null);
    }

    private async ValueTask<StoredResult> StoreAsync(ResultOwner owner, ReadOnlyMemory<byte> bytes, string mediaType, string extension, CancellationToken ct)
    {
        using var content = new MemoryStream(bytes.ToArray(), writable: false);
        var record = await files!.WriteAsync(owner.Tenant, new NewFile
        {
            Name = $"{owner.Tool}-{FileSafe(owner.CallId)}{extension}",
            MediaType = mediaType,
            Run = owner.Run,
            Session = owner.Session,
            Origin = FileOrigin.Tool,
            CreatedAt = time.GetUtcNow(),
        }, content, ct);
        return new StoredResult(record.Id, bytes.Length, mediaType);
    }

    private static string FileSafe(string value) => string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
