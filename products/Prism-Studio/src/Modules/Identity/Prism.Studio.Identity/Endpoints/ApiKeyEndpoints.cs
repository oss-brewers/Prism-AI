using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>
/// <c>/api/v1/api-keys</c> (FR-ID-030): a signed-in user's keys in the workspace the request acts in. Keys are managed
/// from a session only, so that a key cannot make or keep other keys; each user sees and revokes only their own.
/// </summary>
internal static class ApiKeyEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var keys = endpoints.MapGroup("/api/v1/api-keys").WithTags("API keys").Protected()
            .RequireSignedIn("A user's own keys, in a workspace whose membership the handler checks.");
        keys.MapGet("/", ListAsync).WithName("ListApiKeys").Produces<IReadOnlyList<ApiKeyResponse>>();
        keys.MapPost("/", CreateAsync).WithName("CreateApiKey").Produces<CreatedApiKeyResponse>(StatusCodes.Status201Created).Audited("api_key.create", "api_key");
        keys.MapDelete("/{keyId:guid}", RevokeAsync).WithName("RevokeApiKey").Produces(StatusCodes.Status204NoContent).Audited("api_key.revoke", "api_key", "keyId");
    }

    private static async Task<IResult> ListAsync(HttpContext context, IWorkspaceContext workspace, IDispatcher dispatcher) =>
        Caller(context, workspace) is { } caller
            ? (await dispatcher.QueryAsync(new ListApiKeysQuery(caller.User, caller.Workspace), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refusal(context, workspace);

    private static async Task<IResult> CreateAsync(CreateApiKeyRequest request, HttpContext context, IWorkspaceContext workspace, IDispatcher dispatcher)
    {
        if (Caller(context, workspace) is not { } caller)
        {
            return Refusal(context, workspace);
        }

        var result = await dispatcher.SendAsync(new CreateApiKeyCommand(caller.User, caller.Workspace, request.Name, request.Scopes, request.ExpiresAt, request.ResourceScope), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        context.SetAuditTarget(result.Value.Key.Id.ToString());
        return Results.Created(new Uri($"/api/v1/api-keys/{result.Value.Key.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> RevokeAsync(Guid keyId, HttpContext context, IWorkspaceContext workspace, IDispatcher dispatcher)
    {
        if (Caller(context, workspace) is not { } caller)
        {
            return Refusal(context, workspace);
        }

        var result = await dispatcher.SendAsync(new RevokeApiKeyCommand(caller.User, keyId), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    // A session's user in the workspace the request acts in; a request with a key gets nothing here.
    private static (UserId User, WorkspaceId Workspace)? Caller(HttpContext context, IWorkspaceContext workspace) =>
        IsSession(context) && UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var user) && workspace.Current is { } current
            ? (user, current)
            : null;

    private static IResult Refusal(HttpContext context, IWorkspaceContext workspace) =>
        !IsSession(context)
            ? Error.Forbidden(CredentialErrorCodes.SessionRequired, "Manage API keys from a signed-in session, not with a key.").ToProblem()
            : workspace.Current is null
                ? Error.Validation(WorkspaceErrorCodes.Required, $"Name the workspace in the {WorkspaceHeaders.WorkspaceId} header.").ToProblem()
                : Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    private static bool IsSession(HttpContext context) => context.User.FindFirstValue(PrismRagClaimTypes.Credential) == CredentialKinds.Session;
}
