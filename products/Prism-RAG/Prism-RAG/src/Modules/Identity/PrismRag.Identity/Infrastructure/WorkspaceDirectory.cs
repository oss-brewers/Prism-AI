using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Infrastructure;

/// <summary>The workspaces that are not deleted, read from <c>workspaces</c>, which holds every workspace's row.</summary>
internal sealed class WorkspaceDirectory(IServiceScopeFactory scopes) : IWorkspaceDirectory
{
    public async Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Workspaces.AsNoTracking()
            .Where(workspace => workspace.DeletedAt == null)
            .OrderBy(workspace => workspace.Id)
            .Select(workspace => workspace.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Workspaces.AsNoTracking()
            .AnyAsync(candidate => candidate.Id == workspace && candidate.DeletedAt == null, cancellationToken).ConfigureAwait(false);
    }
}
