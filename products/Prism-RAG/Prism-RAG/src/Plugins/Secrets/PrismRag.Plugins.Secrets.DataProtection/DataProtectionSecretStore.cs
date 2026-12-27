using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Sdk;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>
/// Secrets in the table <c>secrets</c>, each encrypted by Data Protection with a purpose that names its workspace
/// (design document 07, section 4): a row copied to another workspace does not decrypt there. A reference is the
/// row's id and never holds the value. Every reveal is counted, and logged at debug level without the value.
/// Keys rotate on their own as well: Data Protection creates the next key before the current one expires.
/// <see cref="RotateKeysAsync"/> rotates at once: it adds a key, retires (revokes) the older ones so that the new key
/// takes over, and re-encrypts every secret with it. A retired key is kept, and still reads what it wrote, so that a
/// secret another host wrote with it just before the rotation stays readable until the next rotation re-encrypts it.
/// </summary>
internal sealed partial class DataProtectionSecretStore : ISecretStore, IDisposable
{
    /// <summary>What every reference this store issues starts with.</summary>
    public const string ReferencePrefix = "dp:";

    private readonly NpgsqlDataSource _source;
    private readonly DataProtectionSecretsOptions _options;
    private readonly bool _isProduction;
    private readonly Lock _gate = new();
    private volatile Protection _protection;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DataProtectionSecretStore> _logger;
    private readonly Meter _meter;
    private readonly Counter<long> _reveals;

    public DataProtectionSecretStore(DataProtectionSecretsOptions options, IHostEnvironment environment, TimeProvider timeProvider, ILogger<DataProtectionSecretStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        _timeProvider = timeProvider;
        _logger = logger;
        _source = NpgsqlDataSource.Create(options.ConnectionString);
        _options = options;
        _isProduction = environment.IsProduction();
        _protection = Protection.Build(options, _isProduction, _source);
        _meter = new Meter(PluginTelemetry.SourceName(SecretsDataProtectionPlugin.PluginId));
        _reveals = _meter.CreateCounter<long>("prism.rag.secrets.reveals", "{reveal}", "Secrets revealed.");
    }

    /// <summary>
    /// The purpose a secret of a scope is encrypted with. A tenant that was a workspace keeps the purpose its secrets were
    /// encrypted with before C6.1 (<c>ws_</c> and its Guid's 32 hexadecimal digits), so that they still decrypt.
    /// </summary>
    internal static string Purpose(TenantId? workspace) =>
        workspace is not { } id ? "PrismRag.Secret|platform|platform"
        : Guid.TryParseExact(id.Value, "D", out var legacy) ? $"PrismRag.Secret|ws_{legacy:N}|workspace"
        : $"PrismRag.Secret|{id}|tenant";

    /// <summary>The protector of a scope's secrets.</summary>
    internal IDataProtector ProtectorFor(TenantId? workspace) => _protection.Provider.CreateProtector(Purpose(workspace));

    /// <inheritdoc />
    public async Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        var id = Guid.CreateVersion7(_timeProvider.GetUtcNow());
        var plaintext = Encoding.UTF8.GetBytes(value);
        byte[] ciphertext;
        try
        {
            ciphertext = ProtectorFor(scope.Workspace).Protect(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        await ExecuteAsync(
            "INSERT INTO secrets (id, tenant_id, name, ciphertext, created_at) VALUES (@id, @workspace, @name, @ciphertext, @now)",
            cancellationToken,
            ("id", id),
            ("workspace", scope.Workspace?.Value),
            ("name", name),
            ("ciphertext", ciphertext),
            ("now", _timeProvider.GetUtcNow())).ConfigureAwait(false);
        return new SecretRef(ReferencePrefix + id.ToString("N"));
    }

    /// <inheritdoc />
    public async Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        var id = IdOf(reference);
        var connection = await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = new NpgsqlCommand("SELECT tenant_id, ciphertext FROM secrets WHERE id = @id", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("id", id);
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw new PermanentPortException("There is no secret for this reference: it was deleted, or it was never stored here.");
                    }

                    TenantId? workspace = await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false) ? null : new TenantId(reader.GetString(0));
                    var ciphertext = await reader.GetFieldValueAsync<byte[]>(1, cancellationToken).ConfigureAwait(false);
                    var value = Unprotect(workspace, ciphertext);
                    var scope = workspace?.ToString() ?? "platform";
                    _reveals.Add(1, new KeyValuePair<string, object?>("scope", workspace is null ? "platform" : "workspace"));
                    LogRevealed(_logger, reference.Value, scope);
                    return value;
                }
            }
        }
    }

    /// <inheritdoc />
    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) =>
        ExecuteAsync("DELETE FROM secrets WHERE id = @id", cancellationToken, ("id", IdOf(reference)));

    /// <inheritdoc />
    public async Task RotateKeysAsync(CancellationToken cancellationToken)
    {
        // The new key is active from now; the older keys are retired, so that it takes over at once.
        var now = _timeProvider.GetUtcNow();
        var keys = _protection.Keys;
        var created = keys.CreateNewKey(now, now + _options.KeyLifetime);
        foreach (var key in keys.GetAllKeys().Where(key => key.KeyId != created.KeyId && !key.IsRevoked))
        {
            keys.RevokeKey(key.KeyId, "Retired by a rotation of the secret store.");
        }

        // Data Protection goes on serving the key ring it has cached for a while after a change. A fresh instance
        // reads the ring as it now is, so that this host encrypts with the new key from here on.
        Renew();

        var connection = await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var rows = new List<(Guid Id, TenantId? Workspace, byte[] Ciphertext)>();
                var select = new NpgsqlCommand("SELECT id, tenant_id, ciphertext FROM secrets FOR UPDATE", connection, transaction);
                await using (select.ConfigureAwait(false))
                {
                    var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            rows.Add((
                                reader.GetGuid(0),
                                await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : new TenantId(reader.GetString(1)),
                                await reader.GetFieldValueAsync<byte[]>(2, cancellationToken).ConfigureAwait(false)));
                        }
                    }
                }

                foreach (var (id, workspace, ciphertext) in rows)
                {
                    var protector = ProtectorFor(workspace);
                    var plaintext = Decrypt(protector, ciphertext);
                    byte[] reprotected;
                    try
                    {
                        reprotected = protector.Protect(plaintext);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plaintext);
                    }

                    var update = new NpgsqlCommand("UPDATE secrets SET ciphertext = @ciphertext, rotated_at = @now WHERE id = @id", connection, transaction);
                    await using (update.ConfigureAwait(false))
                    {
                        update.Parameters.AddWithValue("ciphertext", reprotected);
                        update.Parameters.AddWithValue("now", now);
                        update.Parameters.AddWithValue("id", id);
                        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                LogRotated(_logger, rows.Count);
            }
        }
    }

    public void Dispose()
    {
        _meter.Dispose();
        _protection.Dispose();
        foreach (var retired in _retired)
        {
            retired.Dispose();
        }

        _source.Dispose();
    }

    private void Renew()
    {
        var fresh = Protection.Build(_options, _isProduction, _source);
        Protection previous;
        lock (_gate)
        {
            previous = _protection;
            _protection = fresh;
        }

        // A protector created from the old instance may be in use for a moment yet; its container goes with the store.
        _retired.Add(previous);
    }

    private readonly List<Protection> _retired = [];

    /// <summary>One instance of the plugin's Data Protection: its container, its provider and its key manager.</summary>
    private sealed class Protection(ServiceProvider services) : IDisposable
    {
        public IDataProtectionProvider Provider { get; } = services.GetRequiredService<IDataProtectionProvider>();

        public IKeyManager Keys { get; } = services.GetRequiredService<IKeyManager>();

        public static Protection Build(DataProtectionSecretsOptions options, bool isProduction, NpgsqlDataSource source) =>
            new(DataProtectionSetup.Build(options, isProduction, source));

        public void Dispose() => services.Dispose();
    }

    private string Unprotect(TenantId? workspace, byte[] ciphertext)
    {
        byte[] plaintext;
        try
        {
            plaintext = Decrypt(ProtectorFor(workspace), ciphertext);
        }
        catch (CryptographicException exception)
        {
            throw new PermanentPortException("The secret cannot be decrypted: its key is no longer in the key ring, or the row was moved from the workspace it was stored for.", exception);
        }

        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    // A key retired by a rotation still reads what it wrote: a host that had not yet seen the rotation may have
    // written with it. Any other failure (another workspace's purpose, a key not in the ring) stays a failure.
    private static byte[] Decrypt(IDataProtector protector, byte[] ciphertext) =>
        ((IPersistedDataProtector)protector).DangerousUnprotect(ciphertext, ignoreRevocationErrors: true, out _, out _);

    private static Guid IdOf(SecretRef reference) =>
        reference.Value is { } value && value.StartsWith(ReferencePrefix, StringComparison.Ordinal) && Guid.TryParseExact(value[ReferencePrefix.Length..], "N", out var id)
            ? id
            : throw new PermanentPortException("The reference was not issued by this secret store.");

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = new NpgsqlCommand(sql, connection);
            await using (command.ConfigureAwait(false))
            {
                foreach (var (name, value) in parameters)
                {
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Secret {Reference} revealed for {Scope}")]
    private static partial void LogRevealed(ILogger logger, string reference, string scope);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "A new key was added to the key ring and {Count} secret(s) re-encrypted with it")]
    private static partial void LogRotated(ILogger logger, int count);
}
