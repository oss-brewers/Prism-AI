namespace Prism.Studio.Infrastructure.Security;

/// <summary>Writes a workspace's secret into the host's secret provider (L08, section 5): implemented for each provider that can write. A value
/// is written once and never read back by Studio's API; the runtime reads it at the moment of use.</summary>
public interface ISecretWriter
{
    /// <summary>Whether the provider can write; when it cannot, the operator fills it and Studio only lists names.</summary>
    bool CanWrite { get; }

    /// <summary>Writes a value, the first or a new one; the value's version, 1 for the first.</summary>
    ValueTask<int> WriteAsync(WorkspaceId workspace, string name, string value, CancellationToken ct);

    /// <summary>Removes a value.</summary>
    ValueTask DeleteAsync(WorkspaceId workspace, string name, CancellationToken ct);

    /// <summary>Removes every value of a workspace; the number removed.</summary>
    ValueTask<long> EraseAsync(WorkspaceId workspace, CancellationToken ct);
}

/// <summary>Reads a workspace's secret by its name at the moment of use (L08, section 5), through the host's secret provider: the context plane reads a
/// binding's credential through it at each call (T10.1). The host supplies it where it has a secret provider.</summary>
public interface IWorkspaceSecretReader
{
    /// <summary>The secret's value.</summary>
    ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct);
}

/// <summary>Mints the token that proves to a component, over HTTP, who Studio acts for (L06, section 2.2): ES256, signed by the host's key ring,
/// for one audience, living at most five minutes.</summary>
public interface IServiceTokenSource
{
    /// <summary>A token of the principal for an audience: <c>prism-gateway</c>, <c>prism-agents</c>, <c>prism-workflow</c> or <c>prism-rag</c>.</summary>
    ValueTask<string> MintAsync(Principal principal, string audience, CancellationToken ct);

    /// <summary>The same token, signed HS256 by a key Studio shares with the component instead of by the key ring: for a context binding whose
    /// Prism-RAG trusts a shared key rather than Studio's published keys (T10.1). The key is at least 256 bits.</summary>
    ValueTask<string> MintSharedAsync(Principal principal, string audience, byte[] sharedKey, CancellationToken ct) =>
        throw new NotSupportedException("This token source signs with its key ring only.");
}

/// <summary>The forms of Studio's credentials (L08, section 1.2): a kind's prefix, 12 characters of lookup prefix and 43 of secret.</summary>
public static class CredentialFormat
{
    /// <summary>The prefix of an API key.</summary>
    public const string ApiKey = "psk_";

    /// <summary>The prefix of an embed token.</summary>
    public const string EmbedToken = "pet_";

    /// <summary>The pattern a secret scanner looks for, for both kinds.</summary>
    public const string ScannerPattern = @"\b(psk|pet)_[a-z0-9]{12}_[A-Za-z0-9_-]{43}\b";

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>A new credential of a kind: the whole value, which is shown once, its lookup prefix, and the SHA-256 of the whole, which is stored.</summary>
    public static (string Value, string Prefix, byte[] Hash) New(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        var prefix = string.Create(12, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        });
        var secret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var value = $"{kind}{prefix}_{secret}";
        return (value, prefix, Hash(value));
    }

    /// <summary>The parts of a presented credential: its kind and its lookup prefix; null when it has neither form.</summary>
    public static (string Kind, string Prefix)? Parse(string? value) =>
        value is { Length: 4 + 12 + 1 + 43 } && (value.StartsWith(ApiKey, StringComparison.Ordinal) || value.StartsWith(EmbedToken, StringComparison.Ordinal)) && value[16] == '_'
            ? (value[..4], value[4..16])
            : null;

    /// <summary>The stored hash of a credential.</summary>
    public static byte[] Hash(string value) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));

    /// <summary>Whether a presented credential is the one a hash was made of, in time that does not depend on where they differ.</summary>
    public static bool Matches(string presented, byte[] stored) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Hash(presented), stored);
}
