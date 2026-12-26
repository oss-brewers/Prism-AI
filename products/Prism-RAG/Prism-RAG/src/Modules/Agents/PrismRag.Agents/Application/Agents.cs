using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Agents.Application;

/// <summary>An agent with the entity tag of the version of its row that was read.</summary>
internal sealed record VersionedAgent(AgentDto Agent, uint Version);

/// <summary>An agent's draft with the entity tag of the agent's row.</summary>
internal sealed record VersionedDraft(AgentDraftDto Draft, uint Version);

internal sealed record CreateAgentCommand(WorkspaceId Workspace, CreateAgentRequest Request) : ICommand<VersionedAgent>;

internal sealed record UpdateAgentCommand(WorkspaceId Workspace, AgentId Agent, UpdateAgentRequest Request, uint IfMatch) : ICommand<VersionedAgent>;

internal sealed record DeleteAgentCommand(WorkspaceId Workspace, AgentId Agent) : ICommand<bool>;

internal sealed record SetTagsCommand(WorkspaceId Workspace, AgentId Agent, SetTagsRequest Request) : ICommand<VersionedAgent>;

internal sealed record GetAgentQuery(WorkspaceId Workspace, AgentId Agent) : IQuery<VersionedAgent>;

/// <summary>A page of the agents the caller can see, with all of the tags given, and part of the name.</summary>
internal sealed record ListAgentsQuery(WorkspaceId Workspace, string? Search, IReadOnlyList<string> Tags, PageRequest Page) : IQuery<Page<AgentDto>>;

internal sealed record GetDraftQuery(WorkspaceId Workspace, AgentId Agent) : IQuery<VersionedDraft>;

internal sealed record SaveDraftCommand(WorkspaceId Workspace, AgentId Agent, SaveDraftRequest Request, uint IfMatch) : ICommand<VersionedDraft>;

internal sealed record ValidateDraftQuery(WorkspaceId Workspace, AgentId Agent) : IQuery<ChecklistDto>;

internal sealed record PublishAgentCommand(WorkspaceId Workspace, AgentId Agent, PublishAgentRequest Request) : ICommand<AgentVersionDto>;

internal sealed record ListVersionsQuery(WorkspaceId Workspace, AgentId Agent) : IQuery<IReadOnlyList<AgentVersionDto>>;

internal sealed record GetVersionQuery(WorkspaceId Workspace, AgentId Agent, int Number) : IQuery<AgentVersionDto>;

internal sealed record RenameVersionCommand(WorkspaceId Workspace, AgentId Agent, int Number, RenameVersionRequest Request) : ICommand<AgentVersionDto>;

internal sealed record RestoreVersionCommand(WorkspaceId Workspace, AgentId Agent, int Number) : ICommand<VersionedDraft>;

internal sealed record DeleteVersionCommand(WorkspaceId Workspace, AgentId Agent, int Number) : ICommand<bool>;

/// <summary>What the handlers share: the view of an agent, finding one, and the errors that recur.</summary>
internal static class Agents
{
    public static Error NotFound { get; } = Error.NotFound(AgentsErrors.AgentNotFound, "There is no agent with this id in the workspace, or you cannot see it.");

    public static Error VersionNotFound { get; } = Error.NotFound(AgentsErrors.VersionNotFound, "The agent has no version of this number.");

    public static Error Stale { get; } = Error.PreconditionFailed(EntityTags.Stale, "The agent changed since you read it. Read it again and repeat the change.");

    public static AgentDto ToDto(Agent agent) => new(
        agent.Id,
        agent.Name,
        agent.Description,
        agent.Kind,
        agent.SharingScope.ToWireName(),
        agent.OwnerUserId,
        [.. agent.Tags],
        agent.PublishedVersion,
        agent.DraftHash,
        agent.CreatedAt,
        agent.UpdatedAt);

    public static VersionedAgent Versioned(AgentsDbContext context, Agent agent) => new(ToDto(agent), ConcurrencyToken.Of(context, agent) ?? 0);

    public static AgentVersionDto ToDto(AgentVersion version, Agent agent, bool withCanvas = false) =>
        new(version.Number, version.Name, version.Notes, version.DefinitionHash, version.PublishedAt, version.PublishedBy, version.Number == agent.PublishedVersion)
        {
            Canvas = withCanvas ? Json(version.Definition) : null,
        };

    public static ResourceRef Reference(Agent agent) => new(agent.WorkspaceId, AgentsResources.Agent, agent.Id.ToString(), agent.OwnerUserId, agent.SharingScope);

    public static Task<Agent?> FindAsync(AgentsDbContext context, AgentId id, CancellationToken cancellationToken) =>
        context.Agents.Live().FirstOrDefaultAsync(agent => agent.Id == id, cancellationToken);

    public static Task<AgentVersion?> FindVersionAsync(AgentsDbContext context, AgentId id, int number, CancellationToken cancellationToken) =>
        context.Versions.FirstOrDefaultAsync(version => version.AgentId == id && version.Number == number, cancellationToken);

    public static Result<SharingScope?> ScopeOf(string? text) =>
        text is null ? (SharingScope?)null : SharingScopes.Parse(text).Map(scope => (SharingScope?)scope);

    /// <summary>An empty JSON object.</summary>
    public static JsonElement EmptyObject { get; } = Json("{}");

    public static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}

internal sealed class CreateAgentHandler(AgentsDbContext context, IWorkspaceContext workspace, TimeProvider timeProvider) : ICommandHandler<CreateAgentCommand, VersionedAgent>
{
    public async Task<Result<VersionedAgent>> HandleAsync(CreateAgentCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (workspace.User is not { } owner)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An agent is created by a user.");
        }

        var scope = Agents.ScopeOf(request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        // A template's canvas was read as an agent canvas when it was seeded.
        var canvas = AgentCanvas.Blank;
        if (request.Template is { } slug)
        {
            var template = await context.Templates.AsNoTracking().Where(found => found.Slug == slug).OrderBy(found => found.Locale == "en" ? 0 : 1).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (template is null)
            {
                return Error.NotFound(AgentsErrors.TemplateNotFound, $"There is no template '{slug}'.");
            }

            canvas = template.Definition;
        }

        var created = Agent.Create(AgentId.New(new IdFactory(timeProvider)), command.Workspace, owner, request.Name, request.Description, scope.Value ?? SharingScope.Private, request.Tags, AgentCanvas.Draft(CanvasSerializer.Deserialize(canvas)), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Agents.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Agents.Versioned(context, created.Value);
    }
}

internal sealed class UpdateAgentHandler(AgentsDbContext context, IPermissionService permissions, TimeProvider timeProvider) : ICommandHandler<UpdateAgentCommand, VersionedAgent>
{
    public async Task<Result<VersionedAgent>> HandleAsync(UpdateAgentCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        context.Entry(agent).Property(ConcurrencyToken.PropertyName).OriginalValue = command.IfMatch;
        var scope = Agents.ScopeOf(command.Request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        // Sharing an agent, or making it private again, is its owner's or the workspace's owners' and admins' (design document 07, section 3).
        if (scope.Value is { } newScope && newScope != agent.SharingScope)
        {
            var allowed = await permissions.EnsureAsync(Permission.Delete, Agents.Reference(agent), cancellationToken).ConfigureAwait(false);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }
        }

        var updated = agent.Update(command.Request.Name, command.Request.Description, scope.Value, timeProvider.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Agents.Stale;
        }

        return Agents.Versioned(context, agent);
    }
}

internal sealed class DeleteAgentHandler(AgentsDbContext context, TimeProvider timeProvider) : ICommandHandler<DeleteAgentCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteAgentCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        agent.Delete(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class SetTagsHandler(AgentsDbContext context, TimeProvider timeProvider) : ICommandHandler<SetTagsCommand, VersionedAgent>
{
    public async Task<Result<VersionedAgent>> HandleAsync(SetTagsCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var set = agent.SetTags(command.Request.Tags ?? [], timeProvider.GetUtcNow());
        if (set.IsFailure)
        {
            return set.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Agents.Versioned(context, agent);
    }
}

internal sealed class GetAgentHandler(AgentsDbContext context) : IQueryHandler<GetAgentQuery, VersionedAgent>
{
    public async Task<Result<VersionedAgent>> HandleAsync(GetAgentQuery query, CancellationToken cancellationToken) =>
        await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is { } agent
            ? Agents.Versioned(context, agent)
            : Agents.NotFound;
}

internal sealed class ListAgentsHandler(AgentsDbContext context, IPermissionService permissions) : IQueryHandler<ListAgentsQuery, Page<AgentDto>>
{
    public async Task<Result<Page<AgentDto>>> HandleAsync(ListAgentsQuery query, CancellationToken cancellationToken)
    {
        var visible = await AgentGrants.ReadableAsync(permissions, context.Agents.Live(), cancellationToken).ConfigureAwait(false);
        if (query.Search is { Length: > 0 } search)
        {
            var pattern = $"%{search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            visible = visible.Where(agent => EF.Functions.ILike(agent.Name, pattern));
        }

        foreach (var tag in query.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()))
        {
            visible = visible.Where(agent => agent.Tags.Contains(tag));
        }

        var page = query.Page;
        var offset = page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(decoded.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await visible.OrderByDescending(agent => agent.UpdatedAt).ThenBy(agent => agent.Id).Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<AgentDto>(
            [.. rows.Take(page.Limit).Select(Agents.ToDto)],
            rows.Count > page.Limit ? Cursors.Encode("at:" + (offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            page.IncludeTotal ? await visible.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }
}

internal sealed class GetDraftHandler(AgentsDbContext context, NodeCatalog catalog, ICanvasResourceChecker resources) : IQueryHandler<GetDraftQuery, VersionedDraft>
{
    public async Task<Result<VersionedDraft>> HandleAsync(GetDraftQuery query, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var document = CanvasSerializer.Deserialize(agent.Draft);
        var checklist = await AgentCanvas.ChecklistAsync(document, query.Workspace, catalog, resources, cancellationToken).ConfigureAwait(false);
        return new VersionedDraft(new AgentDraftDto(Agents.Json(CanvasSerializer.Serialize(document)), agent.DraftHash, checklist), ConcurrencyToken.Of(context, agent) ?? 0);
    }
}

/// <summary>Saves a draft: a canvas the platform reads is saved whatever its checklist says, which comes back with it.</summary>
internal sealed class SaveDraftHandler(AgentsDbContext context, NodeCatalog catalog, ICanvasResourceChecker resources, TimeProvider timeProvider) : ICommandHandler<SaveDraftCommand, VersionedDraft>
{
    public async Task<Result<VersionedDraft>> HandleAsync(SaveDraftCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        context.Entry(agent).Property(ConcurrencyToken.PropertyName).OriginalValue = command.IfMatch;
        var document = AgentCanvas.Read(command.Request.Canvas.GetRawText());
        if (document.IsFailure)
        {
            return document.Error;
        }

        agent.SaveDraft(AgentCanvas.Draft(document.Value), timeProvider.GetUtcNow());
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Agents.Stale;
        }

        var checklist = await AgentCanvas.ChecklistAsync(document.Value, command.Workspace, catalog, resources, cancellationToken).ConfigureAwait(false);
        return new VersionedDraft(new AgentDraftDto(Agents.Json(agent.Draft), agent.DraftHash, checklist), ConcurrencyToken.Of(context, agent) ?? 0);
    }
}

internal sealed class ValidateDraftHandler(AgentsDbContext context, NodeCatalog catalog, ICanvasResourceChecker resources) : IQueryHandler<ValidateDraftQuery, ChecklistDto>
{
    public async Task<Result<ChecklistDto>> HandleAsync(ValidateDraftQuery query, CancellationToken cancellationToken) =>
        await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is { } agent
            ? await AgentCanvas.ChecklistAsync(CanvasSerializer.Deserialize(agent.Draft), query.Workspace, catalog, resources, cancellationToken).ConfigureAwait(false)
            : Agents.NotFound;
}

/// <summary>Publishes the draft as the next version, which the agent's runs use from then on (FR-AGT-004).</summary>
internal sealed class PublishAgentHandler(AgentsDbContext context, IWorkspaceContext workspace, NodeCatalog catalog, ICanvasResourceChecker resources, TimeProvider timeProvider) : ICommandHandler<PublishAgentCommand, AgentVersionDto>
{
    public async Task<Result<AgentVersionDto>> HandleAsync(PublishAgentCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An agent is published by a user.");
        }

        var checklist = await AgentCanvas.ChecklistAsync(CanvasSerializer.Deserialize(agent.Draft), command.Workspace, catalog, resources, cancellationToken).ConfigureAwait(false);
        var published = agent.Publish(new IdFactory(timeProvider).NewGuid(), checklist.HasErrors, command.Request.Notes, user, timeProvider.GetUtcNow());
        if (published.IsFailure)
        {
            return published.Error;
        }

        context.Versions.Add(published.Value);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Agents.Stale;
        }

        return Agents.ToDto(published.Value, agent);
    }
}

internal sealed class ListVersionsHandler(AgentsDbContext context) : IQueryHandler<ListVersionsQuery, IReadOnlyList<AgentVersionDto>>
{
    public async Task<Result<IReadOnlyList<AgentVersionDto>>> HandleAsync(ListVersionsQuery query, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var versions = await context.Versions.AsNoTracking().Where(version => version.AgentId == agent.Id).OrderByDescending(version => version.Number).ToListAsync(cancellationToken).ConfigureAwait(false);
        return versions.Select(version => Agents.ToDto(version, agent)).ToList();
    }
}

internal sealed class GetVersionHandler(AgentsDbContext context) : IQueryHandler<GetVersionQuery, AgentVersionDto>
{
    public async Task<Result<AgentVersionDto>> HandleAsync(GetVersionQuery query, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        return await Agents.FindVersionAsync(context, agent.Id, query.Number, cancellationToken).ConfigureAwait(false) is { } version
            ? Agents.ToDto(version, agent, withCanvas: true)
            : Agents.VersionNotFound;
    }
}

internal sealed class RenameVersionHandler(AgentsDbContext context) : ICommandHandler<RenameVersionCommand, AgentVersionDto>
{
    public async Task<Result<AgentVersionDto>> HandleAsync(RenameVersionCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (await Agents.FindVersionAsync(context, agent.Id, command.Number, cancellationToken).ConfigureAwait(false) is not { } version)
        {
            return Agents.VersionNotFound;
        }

        var renamed = version.Rename(command.Request.Name);
        if (renamed.IsFailure)
        {
            return renamed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Agents.ToDto(version, agent);
    }
}

internal sealed class RestoreVersionHandler(AgentsDbContext context, NodeCatalog catalog, ICanvasResourceChecker resources, TimeProvider timeProvider) : ICommandHandler<RestoreVersionCommand, VersionedDraft>
{
    public async Task<Result<VersionedDraft>> HandleAsync(RestoreVersionCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (await Agents.FindVersionAsync(context, agent.Id, command.Number, cancellationToken).ConfigureAwait(false) is not { } version)
        {
            return Agents.VersionNotFound;
        }

        var document = CanvasSerializer.Deserialize(version.Definition);
        agent.Restore(version, AgentCanvas.Draft(document), timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var checklist = await AgentCanvas.ChecklistAsync(document, command.Workspace, catalog, resources, cancellationToken).ConfigureAwait(false);
        return new VersionedDraft(new AgentDraftDto(Agents.Json(agent.Draft), agent.DraftHash, checklist), ConcurrencyToken.Of(context, agent) ?? 0);
    }
}

internal sealed class DeleteVersionHandler(AgentsDbContext context) : ICommandHandler<DeleteVersionCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteVersionCommand command, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, command.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (await Agents.FindVersionAsync(context, agent.Id, command.Number, cancellationToken).ConfigureAwait(false) is not { } version)
        {
            return Agents.VersionNotFound;
        }

        var allowed = agent.CanDelete(version);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        context.Versions.Remove(version);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>The agents the caller may read: their own, those shared with the workspace, and those granted to them (FR-ID-024).</summary>
internal static class AgentGrants
{
    public static ValueTask<IQueryable<Agent>> ReadableAsync(IPermissionService permissions, IQueryable<Agent> source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.FilterReadableAsync(source, AgentsResources.Agent, ids =>
        {
            var granted = ids.Select(id => AgentId.TryParse(id, out var agent) ? agent : default).Where(agent => !agent.IsEmpty).ToList();
            return agent => granted.Contains(agent.Id);
        }, cancellationToken);
    }
}
