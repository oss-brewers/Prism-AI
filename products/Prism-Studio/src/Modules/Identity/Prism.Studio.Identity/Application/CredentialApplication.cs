using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

internal sealed record CreateApiKeyCommand(UserId User, WorkspaceId Workspace, string Name, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresAt, IReadOnlyList<string>? ResourceScope) : ICommand<CreatedApiKeyResponse>;

internal sealed record RevokeApiKeyCommand(UserId User, Guid Key) : ICommand<bool>;

internal sealed record ListApiKeysQuery(UserId User, WorkspaceId Workspace) : IQuery<IReadOnlyList<ApiKeyResponse>>;

internal sealed record IssueEmbedTokenCommand(UserId User, WorkspaceId Workspace, string ResourceKind, string ResourceId, IReadOnlyList<string> AllowedOrigins, DateTimeOffset ExpiresAt) : ICommand<IssuedEmbedTokenResponse>;

internal sealed record RevokeEmbedTokenCommand(UserId User, WorkspaceId Workspace, Guid Token) : ICommand<bool>;

/// <summary>
/// Checks an embed token presented from an origin; the result is the resource it opens. A request from the platform's
/// own origin (<paramref name="SelfOrigin"/>), as its public page in a widget's frame makes, is admitted too: the page's
/// frame-ancestors keep the frame to the token's origins.
/// </summary>
internal sealed record ValidateEmbedTokenQuery(string Token, string? Origin, string? SelfOrigin = null) : IQuery<EmbedGrant>;

/// <summary>What an embed token carries inside its signature.</summary>
internal sealed record EmbedTokenPayload(Guid Id, WorkspaceId Workspace, string ResourceKind, string ResourceId, DateTimeOffset ExpiresAt);

/// <summary>Seals and opens embed tokens. A token whose seal does not hold opens to nothing.</summary>
internal interface IEmbedTokenCodec
{
    string Seal(EmbedTokenPayload payload);

    EmbedTokenPayload? Open(string token);
}

internal static class CredentialErrors
{
    public static Error KeyNotFound { get; } = Error.NotFound(CredentialErrorCodes.KeyNotFound, "You have no API key with this id.");

    public static Error EmbedTokenNotFound { get; } = Error.NotFound(CredentialErrorCodes.EmbedTokenNotFound, "This workspace has no embed token with this id.");

    public static Error EmbedTokenInvalid { get; } = Error.Unauthenticated(CredentialErrorCodes.EmbedTokenInvalid, "The embed token is not valid for this page.");
}

/// <summary>The kinds of resource an embed token can open (FR-ID-031).</summary>
internal static class EmbeddableKinds
{
    public static IReadOnlyList<string> All { get; } = ["assistant", "agent", "search_app"];
}

internal static class ApiKeys
{
    public static ApiKeyResponse Response(ApiKey key) =>
        new(key.Id, key.Name, key.Prefix, key.Scopes, key.ResourceScope, key.ExpiresAt, key.CreatedAt, key.LastUsedAt, key.RevokedAt);

    public static async Task<bool> IsMemberAsync(IdentityDbContext context, UserId user, WorkspaceId workspace, WorkspaceRole minimum, CancellationToken cancellationToken)
    {
        var role = await context.Memberships.Where(member => member.UserId == user && member.WorkspaceId == workspace)
            .Select(member => (WorkspaceRole?)member.Role).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return role is { } held && held.IsAtLeast(minimum);
    }
}

/// <summary>
/// Creates an API key of the caller in the workspace (FR-ID-030). The whole key is returned this once; the
/// database keeps its prefix and the hash of its secret. The key acts with its owner's role, never more.
/// </summary>
internal sealed class CreateApiKeyHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<CreateApiKeyCommand, CreatedApiKeyResponse>
{
    public async Task<Result<CreatedApiKeyResponse>> HandleAsync(CreateApiKeyCommand command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var failures = new List<KeyValuePair<string, string>>();
        var name = command.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ApiKey.MaximumNameLength)
        {
            failures.Add(new("name", $"Enter a name of 1 to {ApiKey.MaximumNameLength} characters."));
        }

        var scopes = (command.Scopes ?? []).Distinct(StringComparer.Ordinal).ToArray();
        if (scopes.Length == 0 || scopes.Any(scope => !Scopes.All.Contains(scope, StringComparer.Ordinal)))
        {
            failures.Add(new("scopes", $"Choose one or more of {string.Join(", ", Scopes.All)}."));
        }

        if (command.ExpiresAt is { } expires && expires <= now)
        {
            failures.Add(new("expiresAt", "Choose a time in the future, or none."));
        }

        var resources = command.ResourceScope?.Distinct(StringComparer.Ordinal).ToArray();
        if (resources is not null && (resources.Length == 0 || resources.Any(resource => resource.Split(':') is not [{ Length: > 0 }, { Length: > 0 }])))
        {
            failures.Add(new("resourceScope", "List resources as kind:id, or leave the list out."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures);
        }

        if (!await ApiKeys.IsMemberAsync(context, command.User, command.Workspace, WorkspaceRole.Viewer, cancellationToken).ConfigureAwait(false))
        {
            return WorkspaceErrors.NotFound;
        }

        var secret = ApiKeySecret.New();
        var key = new ApiKey(new IdFactory(timeProvider).NewGuid(), command.Workspace, command.User, name, secret, scopes, resources, command.ExpiresAt, now);
        context.ApiKeys.Add(key);
        return new CreatedApiKeyResponse(ApiKeys.Response(key), secret.Value);
    }
}

/// <summary>Revokes one of the caller's keys; it stops working with the next request.</summary>
internal sealed class RevokeApiKeyHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RevokeApiKeyCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeApiKeyCommand command, CancellationToken cancellationToken)
    {
        var key = await context.ApiKeys.SingleOrDefaultAsync(candidate => candidate.Id == command.Key && candidate.UserId == command.User, cancellationToken).ConfigureAwait(false);
        if (key is null)
        {
            return CredentialErrors.KeyNotFound;
        }

        key.Revoke(timeProvider.GetUtcNow());
        return true;
    }
}

/// <summary>The caller's keys in the workspace, newest first, without their secrets.</summary>
internal sealed class ListApiKeysHandler(IdentityDbContext context) : IQueryHandler<ListApiKeysQuery, IReadOnlyList<ApiKeyResponse>>
{
    public async Task<Result<IReadOnlyList<ApiKeyResponse>>> HandleAsync(ListApiKeysQuery query, CancellationToken cancellationToken)
    {
        var keys = await context.ApiKeys.AsNoTracking()
            .Where(key => key.UserId == query.User && key.WorkspaceId == query.Workspace)
            .OrderByDescending(key => key.CreatedAt).ThenByDescending(key => key.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return keys.Select(ApiKeys.Response).ToList();
    }
}

/// <summary>
/// Issues an embed token for one resource of the workspace (FR-ID-031); editors and above may. The token is
/// returned this once; the database keeps its hash.
/// </summary>
internal sealed class IssueEmbedTokenHandler(IdentityDbContext context, IEmbedTokenCodec codec, TimeProvider timeProvider) : ICommandHandler<IssueEmbedTokenCommand, IssuedEmbedTokenResponse>
{
    public async Task<Result<IssuedEmbedTokenResponse>> HandleAsync(IssueEmbedTokenCommand command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var failures = new List<KeyValuePair<string, string>>();
        if (!EmbeddableKinds.All.Contains(command.ResourceKind, StringComparer.Ordinal))
        {
            failures.Add(new("resourceKind", $"The kind is one of {string.Join(", ", EmbeddableKinds.All)}."));
        }

        if (string.IsNullOrWhiteSpace(command.ResourceId) || command.ResourceId.Length > 100)
        {
            failures.Add(new("resourceId", "Name the resource by its id."));
        }

        var origins = (command.AllowedOrigins ?? []).Select(origin => origin?.Trim().TrimEnd('/') ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (origins.Length == 0 || origins.Any(origin => !IsOrigin(origin)))
        {
            failures.Add(new("allowedOrigins", "List the origins of the pages that embed it, such as https://example.com."));
        }

        if (command.ExpiresAt <= now)
        {
            failures.Add(new("expiresAt", "Choose a time in the future."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures);
        }

        if (!await ApiKeys.IsMemberAsync(context, command.User, command.Workspace, WorkspaceRole.Editor, cancellationToken).ConfigureAwait(false))
        {
            return WorkspaceErrors.NotFound;
        }

        var id = new IdFactory(timeProvider).NewGuid();
        var token = codec.Seal(new EmbedTokenPayload(id, command.Workspace, command.ResourceKind, command.ResourceId, command.ExpiresAt));
        context.EmbedTokens.Add(new EmbedToken(id, command.Workspace, command.ResourceKind, command.ResourceId, Tokens.Hash(token), origins, command.ExpiresAt, command.User, now));
        return new IssuedEmbedTokenResponse(id, token, command.ExpiresAt);
    }

    private static bool IsOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), origin, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Revokes an embed token of the workspace; editors and above may.</summary>
internal sealed class RevokeEmbedTokenHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RevokeEmbedTokenCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeEmbedTokenCommand command, CancellationToken cancellationToken)
    {
        if (!await ApiKeys.IsMemberAsync(context, command.User, command.Workspace, WorkspaceRole.Editor, cancellationToken).ConfigureAwait(false))
        {
            return WorkspaceErrors.NotFound;
        }

        var token = await context.EmbedTokens.SingleOrDefaultAsync(candidate => candidate.Id == command.Token && candidate.WorkspaceId == command.Workspace, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return CredentialErrors.EmbedTokenNotFound;
        }

        token.Revoke(timeProvider.GetUtcNow());
        return true;
    }
}

/// <summary>
/// Checks an embed token: its seal holds, its row exists with the same hash and workspace, it is neither revoked
/// nor expired, and the request comes from an origin it allows. Every failure is the same error.
/// </summary>
internal sealed class ValidateEmbedTokenHandler(IdentityDbContext context, IEmbedTokenCodec codec, TimeProvider timeProvider) : IQueryHandler<ValidateEmbedTokenQuery, EmbedGrant>
{
    public async Task<Result<EmbedGrant>> HandleAsync(ValidateEmbedTokenQuery query, CancellationToken cancellationToken)
    {
        var payload = string.IsNullOrWhiteSpace(query.Token) ? null : codec.Open(query.Token);
        if (payload is null)
        {
            return CredentialErrors.EmbedTokenInvalid;
        }

        var token = await context.EmbedTokens.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == payload.Id, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var valid = token is not null
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(Tokens.Hash(query.Token)), System.Text.Encoding.ASCII.GetBytes(token.TokenHash))
            && token.WorkspaceId == payload.Workspace
            && token.IsUsable(now)
            && (token.Admits(query.Origin) || (query.SelfOrigin is { Length: > 0 } self && string.Equals(query.Origin?.TrimEnd('/'), self, StringComparison.OrdinalIgnoreCase)));
        return valid ? new EmbedGrant(token!.WorkspaceId, token.ResourceKind, token.ResourceId) { TokenId = token.Id } : CredentialErrors.EmbedTokenInvalid;
    }
}

/// <summary>The embed tokens of a resource, for the module that owns it, through the commands above.</summary>
internal sealed class EmbedTokens(IDispatcher dispatcher, IdentityDbContext context, IEmbedTokenCodec codec, TimeProvider timeProvider) : IEmbedTokens
{
    public async Task<IReadOnlyList<string>?> OriginsAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || codec.Open(token) is not { } payload)
        {
            return null;
        }

        var found = await context.EmbedTokens.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == payload.Id, cancellationToken).ConfigureAwait(false);
        return found is not null
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(Tokens.Hash(token)), System.Text.Encoding.ASCII.GetBytes(found.TokenHash))
            && found.IsUsable(timeProvider.GetUtcNow())
            ? [.. found.AllowedOrigins]
            : null;
    }

    public Task<Result<IssuedEmbedTokenResponse>> IssueAsync(UserId user, WorkspaceId workspace, IssueEmbedTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return dispatcher.SendAsync(new IssueEmbedTokenCommand(user, workspace, request.ResourceKind, request.ResourceId, request.AllowedOrigins, request.ExpiresAt), cancellationToken);
    }

    public async Task<Result<bool>> RevokeAsync(UserId user, WorkspaceId workspace, string resourceKind, string resourceId, Guid token, CancellationToken cancellationToken)
    {
        // A token of another resource is, to this one, a token that does not exist.
        if (!await context.EmbedTokens.AsNoTracking().AnyAsync(candidate => candidate.Id == token && candidate.WorkspaceId == workspace && candidate.ResourceKind == resourceKind && candidate.ResourceId == resourceId, cancellationToken).ConfigureAwait(false))
        {
            return CredentialErrors.EmbedTokenNotFound;
        }

        return await dispatcher.SendAsync(new RevokeEmbedTokenCommand(user, workspace, token), cancellationToken).ConfigureAwait(false);
    }
}
