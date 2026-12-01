using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Endpoints;

/// <summary>The routes of the workspace's tool credentials (FR-TOOL-002): any member lists their names; managing them is an integration's.</summary>
internal sealed class ToolEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var credentials = endpoints.MapApiGroup("tool-credentials", "Agents").Protected();
        credentials.MapGet("/", ListAsync).WithName("ListToolCredentials").Produces<IReadOnlyList<ToolCredentialDto>>().RequirePermission(Permission.Read);
        credentials.MapPost("/", CreateAsync).WithName("CreateToolCredential").Produces<ToolCredentialDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("tool_credential.create", "tool_credential");
        credentials.MapPatch("/{credentialId:guid}", UpdateAsync).WithName("UpdateToolCredential").Produces<ToolCredentialDto>()
            .RequirePermission(Permission.ManageIntegrations).Audited("tool_credential.update", "tool_credential", "credentialId");
        credentials.MapDelete("/{credentialId:guid}", DeleteAsync).WithName("DeleteToolCredential").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("tool_credential.delete", "tool_credential", "credentialId");
    }

    private static async Task<IResult> ListAsync(ToolCredentials credentials, HttpContext context) =>
        Results.Ok(await credentials.ListAsync(context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CreateAsync(CreateToolCredentialRequest request, ToolCredentials credentials, IWorkspaceContext workspace, HttpContext context)
    {
        var created = await credentials.CreateAsync(Workspace(workspace), request, context.RequestAborted).ConfigureAwait(false);
        return created.Match(credential => Results.Created(new Uri($"/api/v1/tool-credentials/{credential.Id}", UriKind.Relative), credential), error => error.ToProblem());
    }

    private static async Task<IResult> UpdateAsync(Guid credentialId, UpdateToolCredentialRequest request, ToolCredentials credentials, IWorkspaceContext workspace, HttpContext context) =>
        (await credentials.UpdateAsync(Workspace(workspace), credentialId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAsync(Guid credentialId, ToolCredentials credentials, HttpContext context)
    {
        var deleted = await credentials.DeleteAsync(credentialId, context.RequestAborted).ConfigureAwait(false);
        return deleted.IsFailure ? deleted.Error.ToProblem() : Results.NoContent();
    }

    private static WorkspaceId Workspace(IWorkspaceContext workspace) =>
        workspace.Current ?? throw new InvalidOperationException("A protected route runs in a workspace.");
}
