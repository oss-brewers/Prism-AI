using Prism.Agents.Tenancy;

namespace Prism.Agents.PrismRag;

/// <summary>A tenant's connection to its Prism-RAG (design 07, section 6.2; CTX-4): the address, the workspace on the other side, the reference
/// to the tenant's API key, and the time a call may take. Read from the tenant's settings for each run, so that a changed connection applies
/// without a restart; a tenant with no address has none.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Endpoint">The address of its Prism-RAG.</param>
/// <param name="Workspace">The workspace the requests act in.</param>
public sealed record PrismRagConnection(TenantId Tenant, Uri Endpoint, string Workspace)
{
    /// <summary>The audience of a user's token for Prism-RAG, as <c>RunRequest.UserTokens</c> and <see cref="Security.IUserTokenProvider"/> name
    /// it: <c>prism-rag</c>.</summary>
    public const string Audience = "prism-rag";

    /// <summary>The reference to the tenant's API key, the service identity; none when null.</summary>
    public string? Credential { get; init; }

    /// <summary>Whether the tenant lets a run with no user retrieve under its API key.</summary>
    public bool AllowServiceIdentity { get; init; }

    /// <summary>The tenant's narrowing of every agent's datasets; none when null.</summary>
    public IReadOnlyList<string>? Datasets { get; init; }

    /// <summary>The time a call may take, where the tenant sets one.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The version of the tenant's settings it was read from.</summary>
    public int SettingsVersion { get; init; }

    /// <summary>The connection of a tenant's settings; null when the settings name no address.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="settings">Its settings.</param>
    /// <param name="version">The version of its settings.</param>
    /// <returns>The connection, or null.</returns>
    public static PrismRagConnection? From(TenantId tenant, PrismRagSettings? settings, int version = 0) =>
        settings?.Endpoint is not { } endpoint
            ? null
            : new PrismRagConnection(tenant, endpoint, string.IsNullOrWhiteSpace(settings.Workspace) ? tenant.Value : settings.Workspace)
            {
                Credential = string.IsNullOrWhiteSpace(settings.Credential) ? null : settings.Credential,
                AllowServiceIdentity = settings.AllowServiceIdentity,
                Datasets = settings.Datasets,
                Timeout = settings.Timeout,
                SettingsVersion = version,
            };

    /// <summary>The datasets an agent may search under this connection: the agent's own, narrowed by the tenant's where it has a list (CTX-6).</summary>
    /// <param name="agent">The agent's datasets.</param>
    /// <returns>The datasets, in the agent's order.</returns>
    public IReadOnlyList<string> Scope(IReadOnlyList<string> agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return Datasets is { } narrowed ? [.. agent.Where(d => narrowed.Contains(d, StringComparer.Ordinal))] : agent;
    }
}
