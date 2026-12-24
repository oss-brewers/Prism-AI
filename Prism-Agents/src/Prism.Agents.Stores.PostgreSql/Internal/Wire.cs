using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql.Internal;

/// <summary>How values are written to and read from the schema (design 02, section 2): enumerations as short snake-case text, times in UTC to the
/// microsecond that <c>timestamptz</c> keeps, hashes as 32 bytes, identifiers as text.</summary>
internal static class Wire
{
    /// <summary>The stored name of an enumeration's value.</summary>
    public static string Name<T>(T value)
        where T : struct, Enum => Names<T>.ToWire.TryGetValue(value, out var name) ? name : throw new ArgumentOutOfRangeException(nameof(value), value, $"{typeof(T).Name} has no value {value}.");

    /// <summary>The stored name of an enumeration's value, or null.</summary>
    public static string? Name<T>(T? value)
        where T : struct, Enum => value is { } v ? Name(v) : null;

    /// <summary>The value of an enumeration that a stored name names.</summary>
    public static T Parse<T>(string name)
        where T : struct, Enum => Names<T>.FromWire.TryGetValue(name, out var value) ? value : throw new InvalidDataException($"The stored value '{name}' names no {typeof(T).Name}.");

    /// <summary>A time as the schema keeps it: UTC, truncated to the microsecond.</summary>
    public static DateTimeOffset Micro(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);

    /// <summary>A time as a parameter of <c>timestamptz</c>.</summary>
    public static DateTime Utc(DateTimeOffset value) => Micro(value).UtcDateTime;

    /// <summary>A time as a parameter of <c>timestamptz</c>, or null.</summary>
    public static object Utc(DateTimeOffset? value) => value is { } v ? Utc(v) : DBNull.Value;

    /// <summary>A time read from <c>timestamptz</c>.</summary>
    public static DateTimeOffset At(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>A SHA-256 as the records give it: lower-case hexadecimal.</summary>
    public static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>The UTF-8 of a JSON value's text, which is what its hash covers (as the in-memory stores hash it).</summary>
    public static byte[] Utf8(JsonElement value) => Encoding.UTF8.GetBytes(value.GetRawText());

    /// <summary>The SHA-256 of bytes.</summary>
    public static byte[] Sha256(byte[] bytes) => SHA256.HashData(bytes);

    /// <summary>A value or <see cref="DBNull"/>.</summary>
    public static object Db(object? value) => value ?? DBNull.Value;

    /// <summary>Refuses an empty tenant: every operation of a store names one (TEN-3).</summary>
    public static string Tenant(TenantId tenant) =>
        string.IsNullOrEmpty(tenant.Value) ? throw new ArgumentException("The tenant is required; every operation of a store names one (TEN-3).", nameof(tenant)) : tenant.Value;

    /// <summary>Invariant text of a number, as SQL's <c>::text</c> writes it.</summary>
    public static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static class Names<T>
        where T : struct, Enum
    {
        public static readonly FrozenDictionary<T, string> ToWire = Enum.GetValues<T>().ToFrozenDictionary(v => v, v => JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()));

        public static readonly FrozenDictionary<string, T> FromWire = ToWire.ToFrozenDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
    }
}

/// <summary>The JSON of the structured columns (<c>jsonb</c> with a format version, keys in snake case; design 02, section 2): limits, settings and
/// errors. Read with the same options as written.</summary>
internal static class StoreJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException($"The stored {typeof(T).Name} is empty.");

    public static string? WriteError(AgentError? error) => error is null ? null : JsonSerializer.Serialize(new StoredError(error.Code, error.Kind, error.Message, error.Retryable,
        error.RetryAfter, error.Metadata?.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value, Options), StringComparer.Ordinal)), Options);

    public static AgentError? ReadError(string? json)
    {
        if (json is null)
        {
            return null;
        }

        var stored = Read<StoredError>(json);
        return new AgentError(stored.Code, stored.Kind, stored.Message, stored.Retryable, stored.RetryAfter,
            stored.Metadata?.ToDictionary(p => p.Key, p => (object?)p.Value, StringComparer.Ordinal));
    }

    /// <summary>The canonical text of an audit record's details (design 09, section 8.2): a JSON object of strings, keys in ordinal order.</summary>
    public static string Canonical(IReadOnlyDictionary<string, string> details)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in details.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static Dictionary<string, string> ReadDetails(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>(StringComparer.Ordinal);

    private sealed record StoredError(string Code, ErrorKind Kind, string Message, bool Retryable, TimeSpan? RetryAfter, Dictionary<string, JsonElement>? Metadata);
}

/// <summary>Where each content column's values belong (design 02, section 9): the associated data of their ciphertext is the tenant, the table,
/// the column and the row's key, all known where each value is written and where it is read. A pending redacted form (<c>*_redacted</c>) is
/// sealed for the column it replaces at the step's commit. A message of a run is keyed by its unique place in the run (run, step, ordinal), since
/// its sequence is given by the database; a message of no run by its sequence, which its append names.</summary>
internal static class Bind
{
    public static ContentBinding Response(TenantId tenant, string run, int step) => new(tenant, "run_steps", "response", Text(run, step));

    public static ContentBinding Arguments(TenantId tenant, string run, int step, string call) => new(tenant, "run_tool_calls", "arguments", Text(run, step, call));

    public static ContentBinding Effective(TenantId tenant, string run, int step, string call) => new(tenant, "run_tool_calls", "effective_arguments", Text(run, step, call));

    public static ContentBinding Result(TenantId tenant, string run, int step, string call) => new(tenant, "run_tool_calls", "result", Text(run, step, call));

    public static ContentBinding Output(TenantId tenant, string run) => new(tenant, "runs", "output", run);

    public static ContentBinding State(TenantId tenant, string session) => new(tenant, "sessions", "state", session);

    public static ContentBinding Message(TenantId tenant, string session, string? run, int? step, int ordinal, long? seq) => new(tenant, "session_messages", "content",
        run is not null
            ? string.Create(CultureInfo.InvariantCulture, $"run:{run}/{(step is { } s ? s.ToString(CultureInfo.InvariantCulture) : "-")}/{ordinal}")
            : seq is { } q ? string.Create(CultureInfo.InvariantCulture, $"seq:{session}/{q}")
            : throw new InvalidOperationException("A message of no run is appended at a sequence the append names; a run's messages name their run."));

    public static ContentBinding Chunk(TenantId tenant, string file, int ordinal) => new(tenant, "file_chunks", "data", Text(file, ordinal));

    private static string Text(string run, int step) => string.Create(CultureInfo.InvariantCulture, $"{run}/{step}");

    private static string Text(string run, int step, string call) => string.Create(CultureInfo.InvariantCulture, $"{run}/{step}/{call}");
}

/// <summary>A content value as a store writes it: its envelope, sealed with the write's key when content is encrypted, and the SHA-256 of the exact
/// content, before redaction and encryption, which audit records name (design 02, section 9).</summary>
internal readonly record struct Sealed(byte[] Envelope, byte[] Sha256)
{
    /// <summary>Seals <paramref name="stored"/>, and hashes <paramref name="exact"/>.</summary>
    public static Sealed Of(DataKey? key, ContentBinding binding, JsonElement exact, JsonElement stored) =>
        new(ContentProtector.Seal(key, binding, stored), Wire.Sha256(Wire.Utf8(exact)));

    /// <summary>Seals and hashes content that is stored as it is.</summary>
    public static Sealed Of(DataKey? key, ContentBinding binding, JsonElement content) => Of(key, binding, content, content);
}

/// <summary>Keyset cursors, newest first by (creation time, identifier), as the in-memory stores write them: a cursor names the last record of its
/// page. The management reader's cursor also names the tenant, since identifiers repeat across tenants.</summary>
internal static class Cursor
{
    public static string Encode(DateTimeOffset created, string id, string? tenant = null) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(tenant is null
            ? string.Create(CultureInfo.InvariantCulture, $"{created.UtcTicks}|{id}")
            : string.Create(CultureInfo.InvariantCulture, $"{created.UtcTicks}|{tenant}|{id}")));

    public static (DateTimeOffset Created, string Id, string? Tenant) Decode(string cursor, bool withTenant = false)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|', withTenant ? 3 : 2);
            if (parts.Length != (withTenant ? 3 : 2))
            {
                throw new FormatException("A part of the cursor is missing.");
            }

            var created = new DateTimeOffset(long.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture), TimeSpan.Zero);
            return withTenant ? (created, parts[2], parts[1]) : (created, parts[1], null);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException)
        {
            throw new ArgumentException("The cursor is not one this store wrote.", nameof(cursor), exception);
        }
    }

    public static int Limit(int limit) =>
        limit is < 1 or > Storage.Page<object>.MaxSize ? throw new ArgumentOutOfRangeException(nameof(limit), limit, $"A page holds from 1 to {Storage.Page<object>.MaxSize} records.") : limit;
}
