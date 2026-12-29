using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.Access.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Application;

/// <summary>Who asks to manage API keys: the subject, the tenant, the role held there, and whether they administer it.</summary>
/// <param name="Subject">The subject.</param>
/// <param name="Tenant">The tenant.</param>
/// <param name="Role">The role held in the tenant, which a new key never exceeds.</param>
/// <param name="Administers">Whether the caller holds <c>rag.admin.manage</c>: they see and revoke every key of the tenant.</param>
internal sealed record KeyManager(string Subject, TenantId Tenant, WorkspaceRole Role, bool Administers);

/// <summary>
/// The API keys of a tenant (L09, section 2): made with a name, permissions (or the older scopes), an optional expiry and
/// dataset or resource scope, and the role the caller holds in the tenant, never more; listed without their secrets, the
/// revoked ones with when; revoked, which removes the key from every host's cache. The secret is shown once, by the request
/// that made the key, and only its hash is kept. A caller sees and revokes the keys they made; an administrator of the
/// tenant, every key of it.
/// </summary>
internal sealed class ApiKeyService(AccessDbContext context, TimeProvider clock, ApiKeyPrincipalCache cache)
{
    public async Task<Result<CreatedApiKeyResponse>> CreateAsync(KeyManager caller, CreateApiKeyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ApiKey.MaximumNameLength)
        {
            failures.Add(new("name", $"Enter a name of 1 to {ApiKey.MaximumNameLength} characters."));
        }

        var role = caller.Role;
        string[] scopes;
        if (request.Permissions is { } asked)
        {
            var permissions = RagPermissions.NormaliseAll(asked);
            if (asked.Count == 0 || asked.Any(permission => RagPermissions.Normalise(permission) is null))
            {
                failures.Add(new("permissions", $"Choose one or more of {string.Join(", ", RagPermissions.All)}."));
            }

            if (request.Scopes is { Count: > 0 })
            {
                failures.Add(new("scopes", "Give permissions or scopes, not both."));
            }

            scopes = Scopes.For(permissions);

            // The key acts with the least role that holds what was asked, within the caller's.
            if (RagPermissions.RoleOf(permissions) is { } needed && !needed.IsAtLeast(role))
            {
                role = needed;
            }
        }
        else
        {
            scopes = [.. (request.Scopes ?? []).Distinct(StringComparer.Ordinal)];
            if (scopes.Length == 0 || scopes.Any(scope => !Scopes.All.Contains(scope, StringComparer.Ordinal)))
            {
                failures.Add(new("scopes", $"Choose one or more of {string.Join(", ", Scopes.All)}, or give permissions."));
            }
        }

        if (request.ExpiresAt is { } expires && expires <= now)
        {
            failures.Add(new("expiresAt", "Choose a time in the future, or none."));
        }

        var resources = request.ResourceScope?.Distinct(StringComparer.Ordinal).ToList();
        if (resources is not null && (resources.Count == 0 || resources.Any(resource => resource.Split(':') is not [{ Length: > 0 }, { Length: > 0 }])))
        {
            failures.Add(new("resourceScope", "List resources as kind:id, or leave the list out."));
        }

        if (request.DatasetScope is { } datasets)
        {
            if (datasets.Count == 0 || datasets.Any(dataset => string.IsNullOrWhiteSpace(dataset) || dataset.AsSpan().IndexOf(':') >= 0))
            {
                failures.Add(new("datasetScope", "List the datasets by id, or leave the list out."));
            }
            else
            {
                resources = [.. resources ?? [], .. datasets.Select(dataset => $"{GrantableResources.Dataset}:{dataset.Trim()}")];
            }
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures);
        }

        var secret = ApiKeySecret.New();
        var key = new ApiKey(new IdFactory(clock).NewGuid(), caller.Tenant, caller.Subject, name, secret, scopes, resources?.Distinct(StringComparer.Ordinal).ToArray(), role, request.ExpiresAt, now);
        context.ApiKeys.Add(key);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedApiKeyResponse(Response(key), secret.Value);
    }

    public async Task<IReadOnlyList<ApiKeyResponse>> ListAsync(KeyManager caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var keys = await Visible(caller).AsNoTracking()
            .OrderByDescending(key => key.CreatedAt).ThenByDescending(key => key.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. keys.Select(Response)];
    }

    public async Task<Result> RevokeAsync(KeyManager caller, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var key = await Visible(caller).SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        if (key is null)
        {
            return Error.NotFound(AccessErrorCodes.NotFound, "You have no API key with this id.");
        }

        key.Revoke(clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Every host forgets the key's principal now, rather than when its cache entry ends.
        await cache.InvalidateAsync(key.Prefix, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public static ApiKeyResponse Response(ApiKey key) =>
        new(key.Id, key.Name, key.Prefix, key.Scopes, key.ResourceScope, key.Role.ToWireName(), key.ExpiresAt, key.LastUsedAt, key.RevokedAt, key.CreatedAt)
        {
            Permissions = [.. Scopes.PermissionsOf(key.Scopes, key.Role).Order(StringComparer.Ordinal)],
            CreatedBy = key.CreatedBy,
        };

    private IQueryable<ApiKey> Visible(KeyManager caller) =>
        caller.Administers
            ? context.ApiKeys.Where(key => key.TenantId == caller.Tenant)
            : context.ApiKeys.Where(key => key.CreatedBy == caller.Subject && key.TenantId == caller.Tenant);
}
