using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Workspaces.Members;

namespace Prism.Studio.Workspaces.Permissions;

/// <summary>The routes of a workspace's directory groups and of grants on resources (L09, section 3.10; T4.3).</summary>
public sealed class PermissionEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var groups = endpoints.MapWorkspaceGroup("groups", "Workspaces");
        groups.MapGet("/", async (GroupService service, int? limit, CancellationToken ct) => (await service.ListAsync(Limit(limit), ct)).ToHttpResult())
            .WithName("ListWorkspaceGroups").WithSummary("The directory groups the workspace knows, with the role each holds here.").Produces<ItemsPage<GroupView>>();
        groups.MapPost("/", async (GroupService service, [FromBody] NewGroup? body, CancellationToken ct) =>
            {
                var added = await service.AddAsync(body, ct);
                return added.IsSuccess ? Results.Json(added.Value, statusCode: StatusCodes.Status201Created) : added.Error!.ToProblem();
            })
            .WithName("AddWorkspaceGroup").WithSummary("Adds a provider's group, or makes one of Studio's own, with a role here or without.")
            .Produces<GroupView>(StatusCodes.Status201Created);
        groups.MapPatch("/{group}", async (string group, GroupService service, [FromBody] GroupChange? body, CancellationToken ct) =>
                (await service.ChangeAsync(group, body, ct)).ToHttpResult())
            .WithName("ChangeWorkspaceGroup").WithSummary("Sets or takes away a group's role here, or sets the members of one of Studio's own groups.").Produces<GroupView>();
        groups.MapDelete("/{group}", async (string group, GroupService service, CancellationToken ct) =>
                (await service.RemoveAsync(group, ct)) is { IsFailure: true } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("RemoveWorkspaceGroup").WithSummary("Takes a group and its role out of the workspace; the group stays in the directory.").Produces(StatusCodes.Status204NoContent);

        var grants = endpoints.MapWorkspaceGroup("grants", "Workspaces");
        grants.MapGet("/", async (GrantService service, string? resourceKind, string? resourceId, int? limit, CancellationToken ct) =>
                (await service.ListAsync(resourceKind, resourceId, Limit(limit), ct)).ToHttpResult())
            .WithName("ListGrants").WithSummary("The grants on resources, or on one resource.").Produces<ItemsPage<GrantView>>();
        grants.MapPost("/", async (GrantService service, [FromBody] NewGrant? body, CancellationToken ct) =>
            {
                var granted = await service.GrantAsync(body, ct);
                return granted.IsSuccess ? Results.Json(granted.Value, statusCode: StatusCodes.Status201Created) : granted.Error!.ToProblem();
            })
            .WithName("Grant").WithSummary("Grants a person or a group a role on one resource, or changes the role they hold on it.")
            .Produces<GrantView>(StatusCodes.Status201Created);
        grants.MapDelete("/{grant}", async (string grant, GrantService service, CancellationToken ct) =>
                (await service.RevokeAsync(grant, ct)) is { IsFailure: true } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("RevokeGrant").WithSummary("Removes a grant.").Produces(StatusCodes.Status204NoContent);
    }

    private static int Limit(int? limit) => Math.Clamp(limit ?? 200, 1, 500);
}

/// <summary>The endpoint filter of a permission held workspace-wide (L08, section 3.1).</summary>
public static class RequirePermissionExtensions
{
    /// <summary>Refuses, with <c>studio.auth.forbidden</c>, a request whose principal is no person holding the permission workspace-wide.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, Permission permission)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddEndpointFilter(async (invocation, next) =>
            invocation.HttpContext.RequestServices.GetRequiredService<IWorkspaceContext>().Holds(permission)
                ? await next(invocation)
                : StudioErrors.Create(StudioErrors.AuthForbidden, $"This needs the permission {permission}, which the caller does not hold.").ToProblem());
        return builder;
    }
}
