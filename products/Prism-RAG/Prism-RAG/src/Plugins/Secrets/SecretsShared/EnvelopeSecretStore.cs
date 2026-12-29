using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Sdk;

namespace PrismRag.Plugins.Secrets.Envelope;

/// <summary>A data key: its bytes, to encrypt with and then forget, and the form the vault's key wrapped it in, to keep.</summary>
/// <param name="Plaintext">The 256-bit key.</param>
/// <param name="Wrapped">The key encrypted by the vault's key, as text.</param>
internal sealed record DataKey(byte[] Plaintext, string Wrapped);

/// <summary>A vault's key service: it makes data keys and wraps them under a key that never leaves it, and rotates that key.</summary>
internal interface IKeyService
{
    /// <summary>A new data key, wrapped under the current version of the vault's key, bound to the context.</summary>
    Task<DataKey> GenerateAsync(string context, CancellationToken cancellationToken);

    /// <summary>The data key a wrapped key stands for. The context must be the one it was wrapped with.</summary>
    Task<byte[]> UnwrapAsync(string wrapped, string context, CancellationToken cancellationToken);

    /// <summary>The same data key wrapped under the current version of the vault's key.</summary>
    Task<string> RewrapAsync(string wrapped, string context, CancellationToken cancellationToken);

    /// <summary>Makes a new version of the vault's key current. Older versions still unwrap what they wrapped.</summary>
    Task RotateAsync(CancellationToken cancellationToken);
}

/// <summary>A vault's secret storage: text values by name, under the plugin's prefix.</summary>
internal interface ISecretVault
{
    /// <summary>Writes a value under a name, replacing any.</summary>
    Task PutAsync(string name, string value, CancellationToken cancellationToken);

    /// <summary>The value under a name, or null when there is none.</summary>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken);

    /// <summary>Removes a name and its value. Removing a name that is not there is not an error.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken);

    /// <summary>Every name under a prefix.</summary>
    IAsyncEnumerable<string> ListAsync(string prefix, CancellationToken cancellationToken);
}

/// <summary>
/// A secret store over a vault (design document 07, section 4), with envelope encryption: each secret is encrypted here
/// with a data key of its own (AES-256-GCM), the data key is wrapped by the vault's key service under a key that never
/// leaves the vault, and the wrapped key, the nonce and the ciphertext are kept together in the vault's secret storage
/// under a name of the secret's scope and id. The scope and the id are the associated data of the encryption and the
/// context of the wrapping, so that an entry copied to another scope does not decrypt there. A reference names the entry
/// and never holds the value. <see cref="RotateKeysAsync"/> makes a new version of the vault's key current and wraps
/// every stored data key again under it; the old versions stay in the vault and still unwrap what a host wrote with them
/// just before the rotation. Every reveal is counted, and logged at debug level without the value.
/// </summary>
internal abstract partial class EnvelopeSecretStore : ISecretStore, IDisposable
{
    private const int Version = 1;

    private readonly IKeyService _keys;
    private readonly ISecretVault _vault;
    private readonly string _prefix;
    private readonly string _referencePrefix;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Meter _meter;
    private readonly Counter<long> _reveals;

    protected EnvelopeSecretStore(string pluginId, string referencePrefix, string prefix, IKeyService keys, ISecretVault vault, TimeProvider timeProvider, ILogger logger)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _prefix = prefix;
        _referencePrefix = referencePrefix + ":";
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _meter = new Meter(PluginTelemetry.SourceName(pluginId));
        _reveals = _meter.CreateCounter<long>("prism.rag.secrets.reveals", "{reveal}", "Secrets revealed.");
    }

    /// <inheritdoc />
    public async Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        var id = Guid.CreateVersion7(_timeProvider.GetUtcNow());
        var scopeKey = ScopeKey(scope);
        var entry = $"{_prefix}-{scopeKey}-{id:N}";
        var context = Context(scopeKey, id);
        var key = await _keys.GenerateAsync(context, cancellationToken).ConfigureAwait(false);
        var plaintext = Encoding.UTF8.GetBytes(value);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[AesGcm.TagByteSizes.MaxSize];
            using (var aes = new AesGcm(key.Plaintext, tag.Length))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, Encoding.UTF8.GetBytes(context));
            }

            var stored = new StoredEntry(Version, scopeKey, name, key.Wrapped, Convert.ToBase64String(nonce), Convert.ToBase64String(ciphertext), Convert.ToBase64String(tag));
            await _vault.PutAsync(entry, JsonSerializer.Serialize(stored, JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(key.Plaintext);
        }

        return new SecretRef(_referencePrefix + entry);
    }

    /// <inheritdoc />
    public async Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        var (entry, scopeKey, id) = Parse(reference);
        var stored = await ReadAsync(entry, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentPortException("There is no secret for this reference: it was deleted, or it was never stored here.");
        if (stored.Scope != scopeKey)
        {
            throw new PermanentPortException("The secret cannot be decrypted: its entry was moved from the scope it was stored for.");
        }

        var context = Context(scopeKey, id);
        var key = await _keys.UnwrapAsync(stored.Key, context, cancellationToken).ConfigureAwait(false);
        var ciphertext = Convert.FromBase64String(stored.Ciphertext);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using (var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize))
            {
                aes.Decrypt(Convert.FromBase64String(stored.Nonce), ciphertext, Convert.FromBase64String(stored.Tag), plaintext, Encoding.UTF8.GetBytes(context));
            }

            _reveals.Add(1, new KeyValuePair<string, object?>("scope", scopeKey == PlatformScope ? "platform" : "workspace"));
            LogRevealed(_logger, reference.Value, scopeKey);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (CryptographicException exception)
        {
            throw new PermanentPortException("The secret cannot be decrypted: its entry was changed, or moved from the scope it was stored for.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <inheritdoc />
    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => _vault.DeleteAsync(Parse(reference).Entry, cancellationToken);

    /// <inheritdoc />
    public async Task RotateKeysAsync(CancellationToken cancellationToken)
    {
        await _keys.RotateAsync(cancellationToken).ConfigureAwait(false);
        var rewrapped = 0;
        await foreach (var entry in _vault.ListAsync(_prefix + "-", cancellationToken).ConfigureAwait(false))
        {
            if (TryParse(entry, out var scopeKey, out var id) && await ReadAsync(entry, cancellationToken).ConfigureAwait(false) is { } stored && stored.Scope == scopeKey)
            {
                var key = await _keys.RewrapAsync(stored.Key, Context(scopeKey, id), cancellationToken).ConfigureAwait(false);
                await _vault.PutAsync(entry, JsonSerializer.Serialize(stored with { Key = key }, JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
                rewrapped++;
            }
        }

        LogRotated(_logger, rewrapped);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the store's meter and, in a derived store, its clients.</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _meter.Dispose();
        }
    }

    private const string PlatformScope = "platform";

    /// <summary>
    /// The scope as an entry's name holds it: <c>platform</c>; a tenant that was a workspace, its Guid as 32 hexadecimal
    /// digits, as before C6.1; any other tenant, <c>t</c> and 32 hexadecimal digits of a SHA-256 of its name, since the
    /// stores allow only letters, digits and hyphens in a name, and a hyphen separates its parts.
    /// </summary>
    internal static string ScopeKey(SecretScope scope) =>
        scope.Workspace is not { } tenant ? PlatformScope
        : Guid.TryParseExact(tenant.Value, "D", out var workspace) ? workspace.ToString("N")
        : "t" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tenant.Value)))[..32];

    /// <summary>What an entry's encryption and wrapping are bound to: its scope and its id.</summary>
    internal static string Context(string scopeKey, Guid id) => $"prismrag-secret|{scopeKey}|{id:N}";

    private async Task<StoredEntry?> ReadAsync(string entry, CancellationToken cancellationToken)
    {
        var text = await _vault.GetAsync(entry, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredEntry>(text, JsonSerializerOptions.Web) is { Version: Version } stored
                ? stored
                : throw new PermanentPortException($"The vault entry '{entry}' was not written by this secret store.");
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The vault entry '{entry}' was not written by this secret store.", exception);
        }
    }

    private (string Entry, string Scope, Guid Id) Parse(SecretRef reference)
    {
        var value = reference.Value;
        if (value is not null && value.StartsWith(_referencePrefix, StringComparison.Ordinal) && TryParse(value[_referencePrefix.Length..], out var scopeKey, out var id))
        {
            return (value[_referencePrefix.Length..], scopeKey, id);
        }

        throw new PermanentPortException("The reference was not issued by this secret store.");
    }

    // An entry's name: the prefix, the scope (platform or 32 hexadecimal digits) and the id (32 hexadecimal digits).
    private bool TryParse(string entry, out string scopeKey, out Guid id)
    {
        scopeKey = string.Empty;
        id = Guid.Empty;
        if (!entry.StartsWith(_prefix + "-", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = entry[(_prefix.Length + 1)..].Split('-');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[1], "N", out id))
        {
            return false;
        }

        scopeKey = parts[0];
        return scopeKey == PlatformScope || Guid.TryParseExact(scopeKey, "N", out _)
            || (scopeKey.Length == 33 && scopeKey[0] == 't' && Guid.TryParseExact(scopeKey[1..], "N", out _));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Secret {Reference} revealed for {Scope}")]
    private static partial void LogRevealed(ILogger logger, string reference, string scope);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "The vault's key was rotated and {Count} secret(s) wrapped again under it")]
    private static partial void LogRotated(ILogger logger, int count);

    /// <summary>An entry as the vault keeps it: the scope and name, the wrapped data key, the nonce, the ciphertext and the tag.</summary>
    private sealed record StoredEntry(int Version, string Scope, string Name, string Key, string Nonce, string Ciphertext, string Tag);
}
