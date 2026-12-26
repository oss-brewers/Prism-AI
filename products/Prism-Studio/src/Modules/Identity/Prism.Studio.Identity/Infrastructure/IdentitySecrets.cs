using Microsoft.AspNetCore.DataProtection;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>Where a secret of the platform is kept.</summary>
internal enum SecretScope
{
    /// <summary>The deployment's, not a workspace's.</summary>
    Platform,
}

/// <summary>What stands in a row for a secret.</summary>
/// <param name="Value">The reference.</param>
internal readonly record struct SecretRef(string Value);

/// <summary>The secrets of the Identity module: an authenticator app's shared secret.</summary>
internal interface ISecretStore
{
    /// <summary>Keeps a secret and returns the reference to store in its place.</summary>
    Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken);

    /// <summary>The secret a reference stands for.</summary>
    Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken);

    /// <summary>Forgets a secret.</summary>
    Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken);
}

/// <summary>Keeps a secret as itself, encrypted by the host's Data Protection key ring (PostgreSQL, T4.7): the reference is the ciphertext, so the
/// user's row holds the secret only in a form the hosts can read. Prism-RAG kept such secrets in its secret store; Studio's secret store is
/// for a workspace's secrets (L08, section 5), and a user's second factor belongs to no workspace.</summary>
internal sealed class ProtectedSecretStore(IDataProtectionProvider protection) : ISecretStore
{
    private const string Prefix = "dp:";

    private readonly IDataProtector _protector = protection.CreateProtector("Prism.Studio.Identity.Secrets");

    public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken) =>
        Task.FromResult(new SecretRef(Prefix + _protector.Protect(value)));

    public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken) =>
        Task.FromResult(reference.Value.StartsWith(Prefix, StringComparison.Ordinal) ? _protector.Unprotect(reference.Value[Prefix.Length..]) : string.Empty);

    // The secret goes with the row that holds its reference.
    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => Task.CompletedTask;
}
