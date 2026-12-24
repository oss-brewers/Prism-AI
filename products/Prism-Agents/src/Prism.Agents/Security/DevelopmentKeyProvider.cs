using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>A key provider for development and tests (design 09, section 9): each tenant's data key of each version is derived with HKDF-SHA256
/// from one master key, so that content written by one process is read by the next that has the same master key. <see cref="Rotate"/> moves
/// writes to a new version; every earlier version stays readable. The host refuses it in production: a master key in configuration or in
/// memory is not a place for the keys of content (design 09, section 9).</summary>
public sealed class DevelopmentKeyProvider : IKeyProvider
{
    private const string Prefix = "dev-";
    private readonly byte[] _master;
    private int _version = 1;

    /// <summary>Creates the provider over a master key.</summary>
    /// <param name="masterKey">At least 32 bytes. They are copied.</param>
    public DevelopmentKeyProvider(ReadOnlySpan<byte> masterKey)
    {
        if (masterKey.Length < DataKey.Length)
        {
            throw new ArgumentException($"A master key has at least {DataKey.Length} bytes.", nameof(masterKey));
        }

        _master = masterKey.ToArray();
    }

    /// <summary>Creates the provider over a master key that only this process knows: content it wrote cannot be read after the process ends.</summary>
    /// <returns>The provider.</returns>
    public static DevelopmentKeyProvider WithRandomKey() => new(RandomNumberGenerator.GetBytes(DataKey.Length));

    /// <summary>The version that writes use, from 1.</summary>
    public int CurrentVersion => Volatile.Read(ref _version);

    /// <summary>Moves writes to the next version of every tenant's key.</summary>
    /// <returns>The new version.</returns>
    public int Rotate() => Interlocked.Increment(ref _version);

    /// <inheritdoc />
    public ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Derive(tenant, purpose, CurrentVersion));
    }

    /// <inheritdoc />
    public ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(keyId.StartsWith(Prefix, StringComparison.Ordinal)
            && int.TryParse(keyId.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version >= 1 && version <= CurrentVersion
            ? Derive(tenant, purpose, version)
            : null);
    }

    private DataKey Derive(TenantId tenant, string purpose, int version)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        var info = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{tenant.Value}\u001F{purpose}\u001F{version}"));
        var material = HKDF.DeriveKey(HashAlgorithmName.SHA256, _master, DataKey.Length, "prism-agents-development"u8.ToArray(), info);
        return new DataKey(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{version}"), material);
    }
}
