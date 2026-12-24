using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>What a store does to content before it writes it and after it reads it (design 02, section 9; design 09, section 9): it redacts it
/// with the host's <see cref="IRedactor"/> for <see cref="RedactionPurpose.Persistence"/> (SEC-8), and encrypts it with AES-256-GCM under the
/// tenant's data key from the host's <see cref="IKeyProvider"/>, bound to the row it belongs to (NFR-SEC-4). Each part is on only when the host
/// registered its service. The SHA-256 a store keeps of content is over the content before redaction and encryption, which audit records name.
/// Every store of Prism-Agents uses one; an adapter's store can too.</summary>
public sealed class ContentProtector
{
    /// <summary>The purpose a content key is asked for.</summary>
    public const string KeyPurpose = "content";

    private static readonly TimeSpan ReadKeyLifetime = TimeSpan.FromMinutes(5);

    private readonly IRedactor? _redactor;
    private readonly IKeyProvider? _keys;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(TenantId Tenant, string KeyId), (DataKey Key, DateTimeOffset Until)> _readKeys = new();

    /// <summary>Creates the protector of a host's stores.</summary>
    /// <param name="redactor">The host's redactor; nothing is redacted when null.</param>
    /// <param name="keys">The host's key provider; nothing is encrypted when null.</param>
    /// <param name="allowLossyResume"><c>Prism:Agents:Redaction:AllowLossyResume</c>: redact what a resumed step needs exactly, the response and
    /// the arguments of calls that have not run, when it is recorded, instead of at the step's commit (design 02, section 9; ADR-017).</param>
    /// <param name="time">The clock of the cache of read keys; the system's when null.</param>
    public ContentProtector(IRedactor? redactor, IKeyProvider? keys, bool allowLossyResume = false, TimeProvider? time = null)
    {
        _redactor = redactor;
        _keys = keys;
        _time = time ?? TimeProvider.System;
        AllowLossyResume = allowLossyResume;
    }

    /// <summary>A protector that neither redacts nor encrypts.</summary>
    public static ContentProtector None { get; } = new(null, null);

    /// <summary>Whether a redactor is registered.</summary>
    public bool Redacts => _redactor is not null;

    /// <summary>Whether a key provider is registered, so that content is encrypted.</summary>
    public bool Encrypts => _keys is not null;

    /// <summary>Whether what a resumed step needs exactly is redacted at once (ADR-017).</summary>
    public bool AllowLossyResume { get; }

    /// <summary>Whether content that a resumed step needs exactly is redacted when it is recorded: a redactor is registered and the lossy resume
    /// is allowed. Otherwise it is kept exact until the step's commit replaces it with its redacted form.</summary>
    public bool RedactsResumeContentAtOnce => Redacts && AllowLossyResume;

    /// <summary>Redacts content for <see cref="RedactionPurpose.Persistence"/>: every string value of the JSON, not its property names, passes
    /// the redactor. A value the redactor leaves unchanged is returned as it was, with its text.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="content">The content.</param>
    /// <returns>The redacted content.</returns>
    /// <exception cref="AgentException"><c>redaction.failed</c> when the redactor throws: the content is not stored.</exception>
    public JsonElement Redact(TenantId tenant, JsonElement content) => TryRedact(tenant, content, out var redacted) ? redacted : content;

    /// <summary>Redacts content, and says whether the redactor changed it.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="content">The content.</param>
    /// <param name="redacted">The redacted content; the content itself when nothing changed.</param>
    /// <returns>True when a string changed.</returns>
    /// <exception cref="AgentException"><c>redaction.failed</c> when the redactor throws.</exception>
    public bool TryRedact(TenantId tenant, JsonElement content, out JsonElement redacted)
    {
        redacted = content;
        if (_redactor is null)
        {
            return false;
        }

        // One pass: each string is redacted once, and the content is kept as it was when nothing changed.
        var context = new RedactionContext(RedactionPurpose.Persistence, tenant);
        var buffer = new ArrayBufferWriter<byte>();
        bool changed;
        using (var writer = new Utf8JsonWriter(buffer))
        {
            changed = Write(writer, content, context);
        }

        if (changed)
        {
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            redacted = document.RootElement.Clone();
        }

        return changed;
    }

    /// <summary>Redacts content that may be null.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="content">The content, or null.</param>
    /// <returns>The redacted content, or null.</returns>
    public JsonElement? Redact(TenantId tenant, JsonElement? content) => content is { } value ? Redact(tenant, value) : null;

    /// <summary>Redacts a text for <see cref="RedactionPurpose.Persistence"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="text">The text, or null.</param>
    /// <returns>The redacted text, or null.</returns>
    public string? Redact(TenantId tenant, string? text) => text is null || _redactor is null ? text : Apply(text, new RedactionContext(RedactionPurpose.Persistence, tenant));

    /// <summary>The key that a write of the tenant's content seals with: the provider's current key, asked once for one write of a store.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The key; null when nothing is encrypted.</returns>
    /// <exception cref="AgentException"><c>content.key_unavailable</c> when the provider fails or returns nothing.</exception>
    public async ValueTask<DataKey?> GetSealingKeyAsync(TenantId tenant, CancellationToken ct)
    {
        if (_keys is null)
        {
            return null;
        }

        try
        {
            return await _keys.GetCurrentKeyAsync(tenant, KeyPurpose, ct) ?? throw KeyUnavailable($"The key provider returned no current key for the tenant '{tenant}'.", null, retryable: false);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or AgentException))
        {
            throw KeyUnavailable($"The key provider failed to give the current key of the tenant '{tenant}'.", exception, retryable: true);
        }
    }

    /// <summary>Wraps a payload in an envelope: in clear when <paramref name="key"/> is null, else encrypted under it and bound to the row.</summary>
    /// <param name="key">The key from <see cref="GetSealingKeyAsync"/>, or null.</param>
    /// <param name="binding">Where the value belongs.</param>
    /// <param name="payload">The payload.</param>
    /// <returns>The envelope.</returns>
    public static byte[] Seal(DataKey? key, ContentBinding binding, ReadOnlySpan<byte> payload)
    {
        if (key is null)
        {
            return ContentEnvelope.Wrap(payload);
        }

        var id = Encoding.UTF8.GetBytes(key.Id);
        var start = 3 + id.Length + ContentEnvelope.NonceLength;
        var envelope = new byte[start + payload.Length + ContentEnvelope.TagLength];
        envelope[0] = ContentEnvelope.FormatVersion;
        envelope[1] = ContentEnvelope.Encrypted;
        envelope[2] = (byte)id.Length;
        id.CopyTo(envelope.AsSpan(3));
        var nonce = envelope.AsSpan(3 + id.Length, ContentEnvelope.NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key.Material, ContentEnvelope.TagLength);
        aes.Encrypt(nonce, payload, envelope.AsSpan(start, payload.Length), envelope.AsSpan(start + payload.Length), binding.ToAssociatedData());
        return envelope;
    }

    /// <summary>Wraps the UTF-8 text of a JSON value.</summary>
    /// <param name="key">The key from <see cref="GetSealingKeyAsync"/>, or null.</param>
    /// <param name="binding">Where the value belongs.</param>
    /// <param name="value">The value.</param>
    /// <returns>The envelope.</returns>
    public static byte[] Seal(DataKey? key, ContentBinding binding, JsonElement value) => Seal(key, binding, Encoding.UTF8.GetBytes(value.GetRawText()));

    /// <summary>Reads the payload of a stored value: in clear as it is, or decrypted with the key its envelope names, which must have been bound to
    /// the same row.</summary>
    /// <param name="binding">Where the value was read from.</param>
    /// <param name="envelope">The stored value.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The payload.</returns>
    /// <exception cref="AgentException"><c>content.corrupt</c> for a value that fails its authentication or is malformed;
    /// <c>content.key_unavailable</c> when the key is not available.</exception>
    public async ValueTask<ReadOnlyMemory<byte>> OpenAsync(ContentBinding binding, byte[] envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (ContentEnvelope.Check(envelope) != ContentEnvelope.Encrypted)
        {
            return envelope.AsMemory(2);
        }

        var (keyId, start) = ContentEnvelope.Header(envelope);
        var key = await ReadKeyAsync(binding.Tenant, keyId, ct);
        var length = envelope.Length - start - ContentEnvelope.NonceLength - ContentEnvelope.TagLength;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(key.Material, ContentEnvelope.TagLength);
            aes.Decrypt(envelope.AsSpan(start, ContentEnvelope.NonceLength), envelope.AsSpan(start + ContentEnvelope.NonceLength, length),
                envelope.AsSpan(start + ContentEnvelope.NonceLength + length, ContentEnvelope.TagLength), plain, binding.ToAssociatedData());
        }
        catch (AuthenticationTagMismatchException exception)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ContentCorrupt,
                $"A stored value of {binding.Table}.{binding.Column} ({binding.Key}) failed its authentication: it was changed, or does not belong to this row."), exception);
        }

        return plain;
    }

    /// <summary>Reads a stored JSON value.</summary>
    /// <param name="binding">Where the value was read from.</param>
    /// <param name="envelope">The stored value.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The value.</returns>
    public async ValueTask<JsonElement> OpenJsonAsync(ContentBinding binding, byte[] envelope, CancellationToken ct)
    {
        var payload = await OpenAsync(binding, envelope, ct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private async ValueTask<DataKey> ReadKeyAsync(TenantId tenant, string keyId, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_readKeys.TryGetValue((tenant, keyId), out var cached) && cached.Until > now)
        {
            return cached.Key;
        }

        if (_keys is null)
        {
            throw KeyUnavailable($"A stored value is encrypted under the key '{keyId}', and no key provider is registered.", null, retryable: false);
        }

        DataKey? key;
        try
        {
            key = await _keys.GetKeyAsync(tenant, KeyPurpose, keyId, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw KeyUnavailable($"The key provider failed to give the key '{keyId}' of the tenant '{tenant}'.", exception, retryable: true);
        }

        if (key is null || !string.Equals(key.Id, keyId, StringComparison.Ordinal))
        {
            throw KeyUnavailable($"The key '{keyId}' that encrypted content of the tenant '{tenant}' is not held by the key provider. Restore the key, or the content cannot be read.",
                null, retryable: false);
        }

        _readKeys[(tenant, keyId)] = (key, now + ReadKeyLifetime);
        return key;
    }

    private static AgentException KeyUnavailable(string message, Exception? inner, bool retryable) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.ContentKeyUnavailable, message) with { Retryable = retryable }, inner);

    private string Apply(string text, RedactionContext context)
    {
        try
        {
            return _redactor!.Redact(text, context) ?? throw new InvalidOperationException("The redactor returned null.");
        }
        catch (Exception exception)
        {
            // The redactor's own message may quote the content: it is not carried.
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RedactionFailed,
                $"The redactor ({_redactor!.GetType().Name}) failed with {exception.GetType().Name}; the content was not stored (SEC-9)."));
        }
    }

    // Writes the redacted form of a value and says whether any string changed.
    private bool Write(Utf8JsonWriter writer, JsonElement value, RedactionContext context)
    {
        var changed = false;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString()!;
                var redacted = Apply(text, context);
                writer.WriteStringValue(redacted);
                changed = !string.Equals(text, redacted, StringComparison.Ordinal);
                break;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    changed |= Write(writer, property.Value, context);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    changed |= Write(writer, item, context);
                }

                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }

        return changed;
    }
}
