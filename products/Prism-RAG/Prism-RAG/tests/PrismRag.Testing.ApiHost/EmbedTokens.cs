using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Identity.Application;
using PrismRag.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.ApiHost;

/// <summary>Embed tokens for the tests of the public routes, issued as the user named would issue them.</summary>
public static class EmbedTokens
{
    /// <summary>Issues a token for a resource, admitting one origin, valid for a day.</summary>
    /// <returns>The token, to send as <c>Authorization: Bearer</c> with the origin.</returns>
    public static async Task<string> IssueAsync(this ApiTestHost host, string email, string workspace, string resourceKind, string resourceId, string origin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        await using var scope = host.App.Services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await identity.Users.Where(candidate => candidate.Email == email).Select(candidate => candidate.Id).SingleAsync(cancellationToken);
        var issued = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new IssueEmbedTokenCommand(user, WorkspaceId.Parse(workspace), resourceKind, resourceId, [origin], scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(1)),
            cancellationToken);
        return issued.IsSuccess ? issued.Value.Token : throw new InvalidOperationException($"The embed token was not issued: {issued.Error.Message}");
    }
}
