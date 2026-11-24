using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Security;

/// <summary>
/// A reference to a stored secret. Tables and configuration hold the reference, never the secret; only
/// <see cref="ISecretStore.RevealAsync"/> turns it back into the value.
/// </summary>
/// <param name="Value">The opaque reference the secret store issued.</param>
public readonly record struct SecretRef(string Value)
{
    /// <summary>True for the default value, which refers to nothing.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;
}

/// <summary>Who a secret belongs to: the platform as a whole, or one workspace.</summary>
public sealed record SecretScope
{
    private SecretScope(WorkspaceId? workspace) => Workspace = workspace;

    /// <summary>A secret of the platform itself, such as the credentials of a shared model provider.</summary>
    public static SecretScope Platform { get; } = new((WorkspaceId?)null);

    /// <summary>The workspace that owns the secret, or null for a platform secret.</summary>
    public WorkspaceId? Workspace { get; }

    /// <summary>A secret that belongs to one workspace and is deleted with it.</summary>
    /// <exception cref="ArgumentException">The workspace id is empty.</exception>
    public static SecretScope ForWorkspace(WorkspaceId workspace) =>
        workspace.IsEmpty
            ? throw new ArgumentException("A workspace secret needs a workspace.", nameof(workspace))
            : new SecretScope(workspace);
}

/// <summary>Stores secrets encrypted and hands out references to them.</summary>
public interface ISecretStore
{
    /// <summary>Stores a secret and returns the reference to keep in its place.</summary>
    Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken);

    /// <summary>Returns the secret a reference stands for. Every call is audited.</summary>
    Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken);

    /// <summary>Deletes a secret. Deleting one that is already gone is not an error.</summary>
    Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken);

    /// <summary>Re-encrypts the stored secrets under a new key.</summary>
    Task RotateKeysAsync(CancellationToken cancellationToken);
}

/// <summary>What an upload being scanned is.</summary>
/// <param name="FileName">The name the file was uploaded under.</param>
/// <param name="MediaType">The media type the platform detected.</param>
/// <param name="Workspace">The workspace that receives the upload.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ScanContext(string FileName, string? MediaType, WorkspaceId Workspace);

/// <summary>What a content scanner decided about an upload.</summary>
/// <param name="IsClean">True when the content may be stored.</param>
/// <param name="Threat">The name of what was found, when it is not clean.</param>
/// <param name="Scanner">The scanner that decided.</param>
public sealed record ScanVerdict(bool IsClean, string? Threat = null, string? Scanner = null)
{
    /// <summary>The verdict for content in which nothing was found.</summary>
    public static ScanVerdict Clean { get; } = new(true);

    /// <summary>The verdict for content that must be refused.</summary>
    public static ScanVerdict Infected(string threat, string? scanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threat);
        return new ScanVerdict(false, threat, scanner);
    }
}

/// <summary>An optional hook that scans an upload before it is stored.</summary>
public interface IContentScanner
{
    /// <summary>Scans the content and says whether it may be stored.</summary>
    Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken cancellationToken);
}

/// <summary>Where redacted text is going.</summary>
public enum RedactionPurpose
{
    /// <summary>The text is about to be sent to a model.</summary>
    ModelCall = 0,

    /// <summary>The text is about to be written to a log or a trace.</summary>
    Logging = 1,
}

/// <summary>Why and for whom text is being redacted.</summary>
/// <param name="Purpose">Where the text is going.</param>
/// <param name="Workspace">The workspace the text belongs to, when there is one.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RedactionContext(RedactionPurpose Purpose, WorkspaceId? Workspace = null);

/// <summary>An optional hook that removes sensitive text before a model call or a log entry.</summary>
public interface IRedactor
{
    /// <summary>Returns the text with what must not leave replaced.</summary>
    string Redact(string text, RedactionContext context);
}
