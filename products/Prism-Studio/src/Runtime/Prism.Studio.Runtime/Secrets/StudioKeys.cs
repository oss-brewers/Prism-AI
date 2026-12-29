using Prism.Agents;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Runtime.Secrets;

/// <summary>The host's secret provider with Studio's own in front (L08, section 5): a workspace's secret, <c>studio/&lt;workspace&gt;/&lt;name&gt;</c>,
/// is read from the values Studio wrote; every other reference, and a workspace secret Studio holds no value of, goes to the provider the host
/// had, which the operator fills.</summary>
public sealed class StudioSecretProvider(ProtectedSecretStore values, ISecretProvider? inner) : ISecretProvider
{
    /// <inheritdoc />
    public async ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.Name.Split('/') is ["studio", var workspace, var name] && WorkspaceId.TryParse(workspace, out var id) && (tenant is null || tenant == workspace)
            && await values.ReadAsync(id, name, ct) is { } value)
        {
            return new SecretValue(value);
        }

        return inner is not null
            ? await inner.GetAsync(reference, tenant, ct)
            : throw new InvalidOperationException($"No secret provider holds '{reference.Name}'.");
    }
}

/// <summary>Prism-Agents' key provider for content at rest (design 02, section 9), over Studio's content keys: a data key for each workspace and
/// purpose, made at its first use, wrapped by the host's Data Protection key ring, which a deployment protects with a certificate or a key service.
/// It closes the gap of T3.6, where production had no provider.</summary>
public sealed class StudioContentKeyProvider(ContentKeyStore keys) : IKeyProvider
{
    /// <inheritdoc />
    public async ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct)
    {
        var (id, material) = await keys.CurrentAsync(Workspace(tenant), purpose, ct);
        return new DataKey(id, material);
    }

    /// <inheritdoc />
    public async ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct) =>
        await keys.FindAsync(Workspace(tenant), purpose, keyId, ct) is { } found ? new DataKey(found.Id, found.Material) : null;

    // Prism-Agents' system tenant has content too (its system chain's records): it is kept under a workspace name no workspace can take.
    private static WorkspaceId Workspace(TenantId tenant) => tenant == TenantId.System ? new WorkspaceId("system") : new WorkspaceId(tenant.Value);
}

/// <summary>Prism-Agents' provider of a run's user's token (design 07, section 6.3): a service token of Studio's for the audience, as the run's user
/// in the run's workspace, so that a run that resumes elsewhere still retrieves as its user.</summary>
public sealed class StudioUserTokenProvider(IServiceTokenSource tokens) : IUserTokenProvider
{
    /// <inheritdoc />
    public async ValueTask<string?> GetTokenAsync(TenantId tenant, RunPrincipal user, string audience, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!WorkspaceId.TryParse(tenant.Value, out var workspace))
        {
            return null;
        }

        // Studio starts a run with its user's subject, user:<id>, which is taken as it is (T10.5); a bare identifier gains the prefix.
        var subject = user.Id.Value.StartsWith("user:", StringComparison.Ordinal) ? user.Id.Value : "user:" + user.Id.Value;
        var principal = new Principal(workspace, subject, PrincipalKind.User);
        return await tokens.MintAsync(principal, audience, ct);
    }
}
