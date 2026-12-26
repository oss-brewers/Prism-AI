using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Agents;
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
        credentials.MapPost("/{credentialId:guid}:test", async (Guid credentialId, ToolCredentials store, IEnumerable<IToolCredentialTester> testers, HttpContext context) =>
                (await store.TestAsync(credentialId, testers, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("TestToolCredential").Produces<ToolCredentialTestDto>().RequirePermission(Permission.ManageIntegrations);

        // The MCP servers (WP-6.9): any member lists them and their tools; registering, testing and changing them is an integration's.
        var mcp = endpoints.MapApiGroup("mcp-servers", "Agents").Protected();
        mcp.MapGet("/", async (McpServers servers, HttpContext context) => Results.Ok(await servers.ListAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListMcpServers").Produces<IReadOnlyList<McpServerDto>>().RequirePermission(Permission.Read);
        mcp.MapPost("/", async (CreateMcpServerRequest request, McpServers servers, IWorkspaceContext workspace, HttpContext context) =>
                (await servers.CreateAsync(Workspace(workspace), request, context.RequestAborted).ConfigureAwait(false)).Match(server => Results.Created(new Uri($"/api/v1/mcp-servers/{server.Id}", UriKind.Relative), server), error => error.ToProblem()))
            .WithName("CreateMcpServer").Produces<McpServerDto>(StatusCodes.Status201Created).RequirePermission(Permission.ManageIntegrations).Audited("mcp_server.create", "mcp_server");
        mcp.MapGet("/{serverId:guid}", async (Guid serverId, McpServers servers, HttpContext context) => (await servers.GetAsync(serverId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetMcpServer").Produces<McpServerDto>().RequirePermission(Permission.Read);
        mcp.MapPatch("/{serverId:guid}", async (Guid serverId, UpdateMcpServerRequest request, McpServers servers, IWorkspaceContext workspace, HttpContext context) =>
                (await servers.UpdateAsync(Workspace(workspace), serverId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateMcpServer").Produces<McpServerDto>().RequirePermission(Permission.ManageIntegrations).Audited("mcp_server.update", "mcp_server", "serverId");
        mcp.MapDelete("/{serverId:guid}", async (Guid serverId, McpServers servers, HttpContext context) =>
            {
                var deleted = await servers.DeleteAsync(serverId, context.RequestAborted).ConfigureAwait(false);
                return deleted.IsFailure ? deleted.Error.ToProblem() : Results.NoContent();
            })
            .WithName("DeleteMcpServer").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.ManageIntegrations).Audited("mcp_server.delete", "mcp_server", "serverId");
        mcp.MapPost("/{serverId:guid}:test", async (Guid serverId, McpServers servers, HttpContext context) => (await servers.TestAsync(serverId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("TestMcpServer").Produces<McpServerTestDto>().RequirePermission(Permission.ManageIntegrations);
        mcp.MapGet("/{serverId:guid}/tools", async (Guid serverId, McpServers servers, HttpContext context) => (await servers.ToolsAsync(serverId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListMcpServerTools").Produces<IReadOnlyList<McpToolDto>>().RequirePermission(Permission.Read);
        var lists = endpoints.MapApiGroup("mcp-servers:import", "Agents").Protected();
        lists.MapPost("/", async (ImportMcpServersRequest request, McpServers servers, IWorkspaceContext workspace, HttpContext context) =>
                (await servers.ImportAsync(Workspace(workspace), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ImportMcpServers").Produces<McpImportResultDto>().RequirePermission(Permission.ManageIntegrations).Audited("mcp_server.import", "mcp_server");
        var exports = endpoints.MapApiGroup("mcp-servers:export", "Agents").Protected();
        exports.MapGet("/", async (McpServers servers, HttpContext context) => Results.Ok(await servers.ExportAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ExportMcpServers").Produces<System.Text.Json.JsonElement>().RequirePermission(Permission.ManageIntegrations);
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
