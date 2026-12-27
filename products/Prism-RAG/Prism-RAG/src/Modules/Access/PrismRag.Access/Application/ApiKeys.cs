using Microsoft.EntityFrameworkCore;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.Access.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Application;

/// <summary>
/// A user's API keys in a tenant (L09, section 2): made with a name, scopes, an optional expiry and resource scope, and the
/// role the caller holds in the tenant, never more; listed without their secrets, the revoked ones with when; revoked. The secret is shown once, by the
/// request that made the key, and only its hash is kept.
/// </summary>
internal sealed class ApiKeyService(AccessDbContext context, TimeProvider clock)
{
    public async Task<Result<CreatedApiKeyResponse>> CreateAsync(UserId user, WorkspaceId tenant, WorkspaceRole role, CreateApiKeyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ApiKey.MaximumNameLength)
        {
            failures.Add(new("name", $"Enter a name of 1 to {ApiKey.MaximumNameLength} characters."));
        }

        var scopes = (request.Scopes ?? []).Distinct(StringComparer.Ordinal).ToArray();
        if (scopes.Length == 0 || scopes.Any(scope => !Scopes.All.Contains(scope, StringComparer.Ordinal)))
        {
            failures.Add(new("scopes", $"Choose one or more of {string.Join(", ", Scopes.All)}."));
        }

        if (request.ExpiresAt is { } expires && expires <= now)
        {
            failures.Add(new("expiresAt", "Choose a time in the future, or none."));
        }

        var resources = request.ResourceScope?.Distinct(StringComparer.Ordinal).ToArray();
        if (resources is not null && (resources.Length == 0 || resources.Any(resource => resource.Split(':') is not [{ Length: > 0 }, { Length: > 0 }])))
        {
            failures.Add(new("resourceScope", "List resources as kind:id, or leave the list out."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures);
        }

        var secret = ApiKeySecret.New();
        var key = new ApiKey(new IdFactory(clock).NewGuid(), tenant, user, name, secret, scopes, resources, role, request.ExpiresAt, now);
        context.ApiKeys.Add(key);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedApiKeyResponse(Response(key), secret.Value);
    }

    public async Task<IReadOnlyList<ApiKeyResponse>> ListAsync(UserId user, WorkspaceId tenant, CancellationToken cancellationToken)
    {
        var keys = await context.ApiKeys.AsNoTracking()
            .Where(key => key.UserId == user && key.WorkspaceId == tenant)
            .OrderByDescending(key => key.CreatedAt).ThenByDescending(key => key.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. keys.Select(Response)];
    }

    public async Task<Result> RevokeAsync(UserId user, WorkspaceId tenant, Guid id, CancellationToken cancellationToken)
    {
        var key = await context.ApiKeys.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.UserId == user && candidate.WorkspaceId == tenant, cancellationToken).ConfigureAwait(false);
        if (key is null)
        {
            return Error.NotFound(AccessErrorCodes.NotFound, "You have no API key with this id.");
        }

        key.Revoke(clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public static ApiKeyResponse Response(ApiKey key) =>
        new(key.Id, key.Name, key.Prefix, key.Scopes, key.ResourceScope, key.Role.ToWireName(), key.ExpiresAt, key.LastUsedAt, key.RevokedAt, key.CreatedAt);
}
