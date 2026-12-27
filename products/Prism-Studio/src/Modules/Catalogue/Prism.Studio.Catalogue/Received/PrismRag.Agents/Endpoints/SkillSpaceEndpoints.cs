using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Agents.Endpoints;

/// <summary>
/// The routes of skill spaces and skills (FR-TOOL-030): any member lists the spaces, reads their skills and searches them;
/// an editor makes, changes, deletes and indexes a space again.
/// </summary>
internal sealed class SkillSpaceEndpointModule : IEndpointModule
{
    /// <summary>The most hits a search answers by default.</summary>
    public const int DefaultTop = 10;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var read = AgentsEndpointModule.ReadScope;
        var write = AgentsEndpointModule.WriteScope;
        var spaces = endpoints.MapApiGroup("skill-spaces", "Skills").Protected();
        spaces.MapGet("/", async (SkillSpaces store, HttpContext context) => Results.Ok(await store.ListAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListSkillSpaces").Produces<IReadOnlyList<SkillSpaceDto>>().RequirePermission(Permission.Read, read);
        spaces.MapPost("/", async (CreateSkillSpaceRequest request, SkillSpaces store, HttpContext context) =>
                (await store.CreateAsync(request, context.RequestAborted).ConfigureAwait(false)).Match(space => Results.Created(new Uri($"/api/v1/skill-spaces/{space.Id}", UriKind.Relative), space), error => error.ToProblem()))
            .WithName("CreateSkillSpace").Produces<SkillSpaceDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, write).Audited("skill_space.create", "skill_space");
        spaces.MapGet("/{skillSpaceId:guid}", async (Guid skillSpaceId, SkillSpaces store, HttpContext context) => (await store.GetAsync(skillSpaceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetSkillSpace").Produces<SkillSpaceDto>().RequirePermission(Permission.Read, read);
        spaces.MapPatch("/{skillSpaceId:guid}", async (Guid skillSpaceId, UpdateSkillSpaceRequest request, SkillSpaces store, HttpContext context) =>
                (await store.UpdateAsync(skillSpaceId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateSkillSpace").Produces<SkillSpaceDto>().RequirePermission(Permission.Create, write).Audited("skill_space.update", "skill_space", "skillSpaceId");
        spaces.MapDelete("/{skillSpaceId:guid}", async (Guid skillSpaceId, SkillSpaces store, HttpContext context) =>
                (await store.DeleteAsync(skillSpaceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("DeleteSkillSpace").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Create, write).Audited("skill_space.delete", "skill_space", "skillSpaceId");
        spaces.MapPost("/{skillSpaceId:guid}:reindex", async (Guid skillSpaceId, SkillSpaces store, HttpContext context) =>
                (await store.ReindexAsync(skillSpaceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ReindexSkillSpace").Produces<SkillSpaceDto>().RequirePermission(Permission.Create, write);
        spaces.MapGet("/{skillSpaceId:guid}/skills", async (Guid skillSpaceId, SkillSpaces store, HttpContext context) =>
                (await store.SkillsAsync(skillSpaceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListSkillSpaceSkills").Produces<IReadOnlyList<SkillDto>>().RequirePermission(Permission.Read, read);
        spaces.MapGet("/{skillSpaceId:guid}/skills/{skillName}", async (Guid skillSpaceId, string skillName, SkillSpaces store, HttpContext context) =>
                (await store.SkillAsync(skillSpaceId, skillName, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetSkillSpaceSkill").Produces<SkillDto>().RequirePermission(Permission.Read, read);

        var skills = endpoints.MapApiGroup("skills", "Skills").Protected();
        skills.MapGet("/search", async (string? q, Guid[]? spaceId, int? top, SkillSearch search, HttpContext context) =>
                (await search.SearchAsync(q, spaceId ?? [], top ?? DefaultTop, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SearchSkills").Produces<IReadOnlyList<SkillHitDto>>().RequirePermission(Permission.Read, read);
    }
}
