using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Security;

namespace PrismRag.Abstractions.Connectors;

/// <summary>What a connector can do beyond a full listing.</summary>
[Flags]
public enum ConnectorCapabilities
{
    /// <summary>Nothing beyond a full listing.</summary>
    None = 0,

    /// <summary>A sync can continue from where the last one stopped.</summary>
    IncrementalCursor = 1 << 0,

    /// <summary>A sync reports items that were deleted at the source.</summary>
    DeletionDetection = 1 << 1,

    /// <summary>Items carry who may read them at the source.</summary>
    Permissions = 1 << 2,
}

/// <summary>How a connector signs in to its source.</summary>
public enum ConnectorAuthMethod
{
    /// <summary>No sign-in.</summary>
    None = 0,

    /// <summary>An API key or token.</summary>
    ApiKey = 1,

    /// <summary>A user name and password.</summary>
    Basic = 2,

    /// <summary>OAuth 2.0 with user consent.</summary>
    OAuth = 3,

    /// <summary>A service account key.</summary>
    ServiceAccount = 4,
}

/// <summary>What a connector is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ConnectorDescriptor
{
    /// <summary>The id of the connector, for example <c>s3</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The ways it can sign in.</summary>
    public required IReadOnlyList<ConnectorAuthMethod> AuthMethods { get; init; }

    /// <summary>What it can do beyond a full listing.</summary>
    public ConnectorCapabilities Capabilities { get; init; } = ConnectorCapabilities.None;

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument ConfigSchema { get; init; } = JsonSchemaDocument.Empty;
}

/// <summary>What a connector signs in with. The secret itself stays in the secret store.</summary>
/// <param name="Method">How the connector signs in.</param>
/// <param name="Secret">The reference to the key, password or tokens.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ConnectorCredential(ConnectorAuthMethod Method, SecretRef Secret)
{
    /// <summary>When an access token stops working, for a credential that expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The account the credential belongs to, for display.</summary>
    public string? Account { get; init; }
}

/// <summary>The settings of one configured source.</summary>
/// <param name="Settings">The settings, as the connector's schema describes them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ConnectorConfig(JsonElement Settings)
{
    /// <summary>What to sign in with.</summary>
    public ConnectorCredential? Credential { get; init; }
}

/// <summary>The identity of an item at its source.</summary>
/// <param name="ExternalId">The id the source knows the item by. With the link it identifies the item.</param>
/// <param name="Version">The source's version tag, which changes when the item changes.</param>
/// <param name="ModifiedAt">When the item last changed at the source.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SourceItemRef(string ExternalId, string? Version = null, DateTimeOffset? ModifiedAt = null);

/// <summary>An item a sync found: a file, a page, a message.</summary>
/// <param name="Reference">Its identity at the source.</param>
/// <param name="Name">Its name or title.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SourceItem(SourceItemRef Reference, string Name)
{
    /// <summary>The media type, when the source says.</summary>
    public string? MediaType { get; init; }

    /// <summary>The length in bytes, when the source says.</summary>
    public long? Length { get; init; }

    /// <summary>The link back to the item at its source.</summary>
    public Uri? Url { get; init; }

    /// <summary>The folder path at the source.</summary>
    public string? Path { get; init; }

    /// <summary>True when the item was deleted at the source.</summary>
    public bool IsDeleted { get; init; }

    /// <summary>
    /// The users and groups that may read the item at the source, when the connector reports permissions
    /// (<see cref="ConnectorCapabilities.Permissions"/>), in the forms of <see cref="SourcePrincipals"/>. None means the
    /// connector reports none for the item, which every reader of the dataset may then read.
    /// </summary>
    public IReadOnlyList<string> AllowedPrincipals { get; init; } = [];

    /// <summary>Further values from the source, which become document metadata.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>
/// The forms of the principals a connector reports for an item (FR-CON-011; design document 07, section 3.3). The platform
/// maps a user by address and a group by its identity provider's id or its name to its own users and groups; a principal
/// it cannot map gives no one access, and <see cref="Anyone"/> or a domain opens the item to every reader of the dataset.
/// </summary>
public static class SourcePrincipals
{
    /// <summary>Everyone, such as a file shared with anyone who has the link.</summary>
    public const string Anyone = "anyone";

    /// <summary>The prefix of a user's principal.</summary>
    public const string UserPrefix = "user:";

    /// <summary>The prefix of a group's principal.</summary>
    public const string GroupPrefix = "group:";

    /// <summary>The prefix of a whole domain's principal.</summary>
    public const string DomainPrefix = "domain:";

    /// <summary>A user, by email address.</summary>
    public static string User(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        return UserPrefix + email.Trim().ToLowerInvariant();
    }

    /// <summary>A group, by its identity provider's id, its address or its name.</summary>
    public static string Group(string group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        return GroupPrefix + group.Trim();
    }

    /// <summary>Everyone of a domain, such as <c>example.org</c>.</summary>
    public static string Domain(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        return DomainPrefix + domain.Trim().ToLowerInvariant();
    }
}

/// <summary>A request for one sync window.</summary>
/// <param name="Config">The settings of the source.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SyncRequest(ConnectorConfig Config)
{
    /// <summary>The checkpoint of the last batch that was processed, or null to start from the beginning.</summary>
    public string? Checkpoint { get; init; }

    /// <summary>Only items changed since this time, for a connector without a cursor of its own.</summary>
    public DateTimeOffset? ModifiedSince { get; init; }
}

/// <summary>Some items of a sync and the point to resume from once they are processed.</summary>
/// <param name="Items">The items.</param>
/// <param name="Checkpoint">Where to resume from. The platform stores it once the batch is processed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SourceBatch(IReadOnlyList<SourceItem> Items, string? Checkpoint);

/// <summary>A request for a listing of everything a source holds.</summary>
/// <param name="Config">The settings of the source.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SnapshotRequest(ConnectorConfig Config);

/// <summary>Reads items from an outside source so that they can be ingested.</summary>
public interface IDataSourceConnector
{
    /// <summary>What the connector is.</summary>
    ConnectorDescriptor Descriptor { get; }

    /// <summary>Checks the settings and that the source can be reached with them.</summary>
    Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken);

    /// <summary>Yields the items of one sync window in batches. Each batch carries the point to resume from.</summary>
    IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken cancellationToken);

    /// <summary>Lists the identity of everything the source holds, so that what has gone can be pruned.</summary>
    IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken cancellationToken);

    /// <summary>Downloads the body of an item. The caller disposes the stream.</summary>
    Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken);
}

/// <summary>The OAuth endpoints of a source.</summary>
/// <param name="AuthorizationEndpoint">Where the user gives consent.</param>
/// <param name="TokenEndpoint">Where a code is exchanged for tokens.</param>
/// <param name="Scopes">The scopes to ask for.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OAuthDescriptor(Uri AuthorizationEndpoint, Uri TokenEndpoint, IReadOnlyList<string> Scopes)
{
    /// <summary>True when the source supports proof keys for the code exchange.</summary>
    public bool UsesPkce { get; init; } = true;
}

/// <summary>What the source sent back after the user gave consent.</summary>
/// <param name="Code">The authorisation code.</param>
/// <param name="RedirectUri">The redirect address the consent was asked with.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OAuthCallback(string Code, Uri RedirectUri)
{
    /// <summary>The proof key, when one was used.</summary>
    public string? CodeVerifier { get; init; }

    /// <summary>The settings of the source the consent is for.</summary>
    public ConnectorConfig? Config { get; init; }
}

/// <summary>Implemented by a connector that signs in with OAuth.</summary>
public interface IOAuthConnector
{
    /// <summary>The OAuth endpoints and scopes.</summary>
    OAuthDescriptor OAuth { get; }

    /// <summary>Exchanges an authorisation code for a credential.</summary>
    Task<ConnectorCredential> ExchangeAsync(OAuthCallback callback, CancellationToken cancellationToken);

    /// <summary>Renews a credential that is about to expire.</summary>
    Task<ConnectorCredential> RefreshAsync(ConnectorCredential credential, CancellationToken cancellationToken);
}
