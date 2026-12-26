using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

/// <summary>
/// The search apps as the API manages them (FR-SRCH-001, FR-SRCH-004): created, listed, read, replaced and deleted within
/// the sharing rules; opened to the public and closed; their embed tokens issued and revoked; and the public app an embed
/// token opens. The permission filter has checked the app a route names before any of these runs.
/// </summary>
internal sealed class SearchApps(ConversationsDbContext context, IWorkspaceContext workspace, IPermissionService permissions, IEmbedTokens tokens, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound(SearchAppErrors.NotFound, "The search app does not exist, or you cannot see it.");

    private static readonly Error _notPublic = Error.NotFound(SearchAppErrors.NotPublic, "There is no public search app of this id.");

    public static ResourceRef Reference(SearchApp app) => new(app.WorkspaceId, SearchAppResources.SearchApp, app.Id.ToString(), app.OwnerUserId, app.SharingScope);

    public async Task<Result<SearchAppDto>> CreateAsync(SearchAppRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A search app is created by a user in a workspace.");
        }

        var created = SearchApp.Create(IdFactory.System.NewGuid(), current, user, request, clock.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.SearchApps.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return created.Value.ToDto();
    }

    public async Task<Result<SearchAppDto>> UpdateAsync(Guid id, SearchAppRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.SearchApps.FirstOrDefaultAsync(app => app.Id == id, cancellationToken).ConfigureAwait(false) is not { } app)
        {
            return NotFound;
        }

        // Sharing an app, or making it private again, is its owner's or the workspace's owners' and admins'.
        if (request.SharingScope is { } named && SharingScopes.TryParse(named, out var scope) && scope != app.SharingScope)
        {
            var allowed = await permissions.EnsureAsync(Permission.Delete, Reference(app), cancellationToken).ConfigureAwait(false);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }
        }

        var replaced = app.Replace(request, clock.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return app.ToDto();
    }

    public async Task<Result<SearchAppDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.SearchApps.AsNoTracking().FirstOrDefaultAsync(app => app.Id == id, cancellationToken).ConfigureAwait(false) is { } app ? app.ToDto() : NotFound;

    /// <summary>The app a route names, for a search.</summary>
    public Task<SearchApp?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.SearchApps.AsNoTracking().FirstOrDefaultAsync(app => app.Id == id, cancellationToken);

    public async Task<Result<IReadOnlyList<SearchAppDto>>> ListAsync(CancellationToken cancellationToken)
    {
        var readable = await permissions.FilterReadableAsync(context.SearchApps.AsNoTracking(), SearchAppResources.SearchApp, ids =>
        {
            var granted = ids.Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).Where(id => id != Guid.Empty).ToList();
            return app => granted.Contains(app.Id);
        }, cancellationToken).ConfigureAwait(false);
        var apps = await readable.OrderBy(app => app.Name).ThenBy(app => app.Id).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        return apps.Select(app => app.ToDto()).ToList();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.SearchApps.FirstOrDefaultAsync(app => app.Id == id, cancellationToken).ConfigureAwait(false) is not { } app)
        {
            return NotFound;
        }

        context.SearchApps.Remove(app);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<SearchAppPublishSettingsDto>> PublishingAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } app ? new SearchAppPublishSettingsDto(app.IsPublic) : NotFound;

    public async Task<Result<SearchAppPublishSettingsDto>> SetPublishingAsync(Guid id, SearchAppPublishSettingsDto settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (await context.SearchApps.FirstOrDefaultAsync(app => app.Id == id, cancellationToken).ConfigureAwait(false) is not { } app)
        {
            return NotFound;
        }

        app.Publishing(settings.Public, clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SearchAppPublishSettingsDto(app.IsPublic);
    }

    public async Task<Result<IssuedEmbedTokenResponse>> IssueAsync(Guid id, IssueSearchAppEmbedTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user || workspace.Current is not { } current || await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } app)
        {
            return NotFound;
        }

        if (!app.IsPublic)
        {
            return Error.Conflict(SearchAppErrors.NotPublic, "Open the search app to the public before issuing embed tokens for it.");
        }

        return await tokens.IssueAsync(user, current, new IssueEmbedTokenRequest(SearchAppResources.SearchApp, id.ToString(), request.AllowedOrigins ?? [], request.ExpiresAt), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result> RevokeAsync(Guid id, Guid token, CancellationToken cancellationToken)
    {
        if (workspace.User is not { } user || workspace.Current is not { } current)
        {
            return NotFound;
        }

        var revoked = await tokens.RevokeAsync(user, current, SearchAppResources.SearchApp, id.ToString(), token, cancellationToken).ConfigureAwait(false);
        return revoked.IsFailure ? revoked.Error : Result.Success();
    }

    /// <summary>
    /// The public app an embed token opens: no grant, a grant for another resource, or an app no longer public is not
    /// found, so that whether it exists is not said.
    /// </summary>
    public async Task<Result<SearchApp>> OpenAsync(EmbedGrant? grant, string id, CancellationToken cancellationToken) =>
        grant is not null && grant.Opens(SearchAppResources.SearchApp, id) && Guid.TryParse(id, out var parsed)
            && await context.SearchApps.AsNoTracking().FirstOrDefaultAsync(app => app.Id == parsed && app.IsPublic, cancellationToken).ConfigureAwait(false) is { } app
            ? app
            : _notPublic;

    public static PublicSearchAppDto Describe(SearchApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new PublicSearchAppDto(app.Id, app.Name, app.Description, app.Features);
    }
}
