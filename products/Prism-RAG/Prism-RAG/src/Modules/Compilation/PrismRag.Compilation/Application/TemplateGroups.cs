using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

internal sealed record CreateTemplateGroupCommand(TemplateGroupRequest Request) : ICommand<TemplateGroupDto>;

internal sealed record UpdateTemplateGroupCommand(Guid Group, TemplateGroupRequest Request) : ICommand<TemplateGroupDto>;

internal sealed record DeleteTemplateGroupCommand(Guid Group) : ICommand<bool>;

internal sealed record GetTemplateGroupQuery(Guid Group) : IQuery<TemplateGroupDto>;

internal sealed record ListTemplateGroupsQuery : IQuery<IReadOnlyList<TemplateGroupDto>>;

internal sealed record BuiltinTemplatesQuery : IQuery<IReadOnlyList<BuiltinTemplateDto>>;

internal sealed record CompilationStatusQuery(DatasetId Dataset) : IQuery<CompilationStatusDto>;

internal sealed record RegenerateArtifactsCommand(DatasetId Dataset, RegenerateArtifactsRequest Request) : ICommand<RegenerateArtifactsResponse>;

/// <summary>What the template group handlers share.</summary>
internal static class TemplateGroups
{
    public static readonly Error NotFound = Error.NotFound(CompilationErrors.TemplateGroupNotFound, "The template group does not exist, or you cannot see it.");

    public static readonly Error DatasetNotFound = Error.NotFound(CompilationErrors.DatasetNotFound, "The dataset does not exist, or you cannot see it.");

    public static ResourceRef Reference(TemplateGroup group) => new(group.WorkspaceId, CompilationResources.TemplateGroup, group.Id.ToString(), group.OwnerUserId, group.SharingScope);
}

internal sealed class CreateTemplateGroupHandler(CompilationDbContext context, IKnowledgeContext workspace, CompilerRegistry registry, TimeProvider clock) : ICommandHandler<CreateTemplateGroupCommand, TemplateGroupDto>
{
    public async Task<Result<TemplateGroupDto>> HandleAsync(CreateTemplateGroupCommand command, CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A template group is created by a user in a workspace.");
        }

        var created = TemplateGroup.Create(IdFactory.System.NewGuid(), current, user, command.Request, registry.Schemas, clock.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Groups.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return created.Value.ToDto();
    }
}

internal sealed class UpdateTemplateGroupHandler(CompilationDbContext context, IKnowledgeAuthorizer permissions, CompilerRegistry registry, TimeProvider clock) : ICommandHandler<UpdateTemplateGroupCommand, TemplateGroupDto>
{
    public async Task<Result<TemplateGroupDto>> HandleAsync(UpdateTemplateGroupCommand command, CancellationToken cancellationToken)
    {
        if (await context.Groups.Include(group => group.Templates).FirstOrDefaultAsync(group => group.Id == command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return TemplateGroups.NotFound;
        }

        // Sharing a group, or making it private again, is its owner's or the workspace's owners' and admins'. The request
        // replaces the group whole, so a scope left out makes it private.
        var scope = command.Request.SharingScope is { } named && SharingScopes.TryParse(named, out var parsed) ? parsed : SharingScope.Private;
        if (scope != group.SharingScope)
        {
            var allowed = await permissions.EnsureAsync(Permission.Delete, TemplateGroups.Reference(group), cancellationToken).ConfigureAwait(false);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }
        }

        var old = group.Templates.ToList();
        var replaced = group.Replace(command.Request, registry.Schemas, clock.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        context.Templates.RemoveRange(old);
        context.Templates.AddRange(group.Templates);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return group.ToDto();
    }
}

internal sealed class DeleteTemplateGroupHandler(CompilationDbContext context) : ICommandHandler<DeleteTemplateGroupCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteTemplateGroupCommand command, CancellationToken cancellationToken)
    {
        if (await context.Groups.FirstOrDefaultAsync(group => group.Id == command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return TemplateGroups.NotFound;
        }

        context.Groups.Remove(group);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class GetTemplateGroupHandler(CompilationDbContext context, IKnowledgeAuthorizer permissions) : IQueryHandler<GetTemplateGroupQuery, TemplateGroupDto>
{
    public async Task<Result<TemplateGroupDto>> HandleAsync(GetTemplateGroupQuery query, CancellationToken cancellationToken) =>
        await permissions.FilterReadable(context.Groups.Include(group => group.Templates).AsNoTracking()).FirstOrDefaultAsync(group => group.Id == query.Group, cancellationToken).ConfigureAwait(false) is { } group
            ? group.ToDto()
            : TemplateGroups.NotFound;
}

internal sealed class ListTemplateGroupsHandler(CompilationDbContext context, IKnowledgeAuthorizer permissions) : IQueryHandler<ListTemplateGroupsQuery, IReadOnlyList<TemplateGroupDto>>
{
    public async Task<Result<IReadOnlyList<TemplateGroupDto>>> HandleAsync(ListTemplateGroupsQuery query, CancellationToken cancellationToken)
    {
        var groups = await permissions.FilterReadable(context.Groups.Include(group => group.Templates).AsNoTracking()).OrderBy(group => group.Name).ThenBy(group => group.Id).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        return groups.Select(group => group.ToDto()).ToList();
    }
}

internal sealed class BuiltinTemplatesHandler(CompilerRegistry registry) : IQueryHandler<BuiltinTemplatesQuery, IReadOnlyList<BuiltinTemplateDto>>
{
    public Task<Result<IReadOnlyList<BuiltinTemplateDto>>> HandleAsync(BuiltinTemplatesQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success(registry.Builtins()));
}

/// <summary>
/// The compilation status of a dataset (FR-KC-021), from the backlog and the runs: per kind, the changes waiting, whether a
/// run goes on, when one last succeeded and why the last one failed.
/// </summary>
internal sealed class CompilationStatusHandler(CompilationDbContext context, IDatasetCatalog datasets, TimeProvider clock) : IQueryHandler<CompilationStatusQuery, CompilationStatusDto>
{
    public async Task<Result<CompilationStatusDto>> HandleAsync(CompilationStatusQuery query, CancellationToken cancellationToken)
    {
        if ((await datasets.ReadableAsync([query.Dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return TemplateGroups.DatasetNotFound;
        }

        var now = clock.GetUtcNow();
        var backlog = await context.Backlog.AsNoTracking().Where(item => item.DatasetId == query.Dataset)
            .Select(item => new { item.Kind, Claimed = item.ClaimedBy != null && item.ClaimedUntil > now }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var runs = await context.Runs.AsNoTracking().Where(run => run.DatasetId == query.Dataset)
            .GroupBy(run => run.Kind)
            .Select(group => new
            {
                Kind = group.Key,
                Running = group.Any(run => run.Status == CompileRunStates.Running),
                LastSuccess = group.Where(run => run.Status == CompileRunStates.Succeeded).Max(run => (DateTimeOffset?)run.FinishedAt),
                Last = group.OrderByDescending(run => run.StartedAt).Select(run => new { run.Status, run.Error }).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var kinds = backlog.Select(item => item.Kind).Concat(runs.Select(run => run.Kind)).Distinct(StringComparer.Ordinal)
            .OrderBy(kind => ArtifactKinds.All.ToList().IndexOf(kind) is var index and >= 0 ? index : int.MaxValue).ThenBy(kind => kind, StringComparer.Ordinal);
        var statuses = new List<CompilationKindStatus>();
        foreach (var kind in kinds)
        {
            var waiting = backlog.Count(item => item.Kind == kind);
            var run = runs.FirstOrDefault(found => found.Kind == kind);
            var running = (run?.Running ?? false) || backlog.Any(item => item.Kind == kind && item.Claimed);
            var failed = run?.Last?.Status == CompileRunStates.Failed;
            var state = running ? "running" : waiting > 0 ? "pending" : failed ? "failed" : "idle";
            statuses.Add(new CompilationKindStatus(kind, state, waiting, run?.LastSuccess, failed ? run?.Last?.Error : null));
        }

        return new CompilationStatusDto(query.Dataset, statuses);
    }
}

/// <summary>
/// Regeneration (FR-KC-023): every artifact of a dataset, those of a kind, or those of a document, compiled again in the
/// background with the template group and model of the kind's last run, manual edits replaced.
/// </summary>
internal sealed class RegenerateArtifactsHandler(CompilationDbContext context, BacklogStore backlog, IDatasetCatalog datasets, TimeProvider clock) : ICommandHandler<RegenerateArtifactsCommand, RegenerateArtifactsResponse>
{
    public async Task<Result<RegenerateArtifactsResponse>> HandleAsync(RegenerateArtifactsCommand command, CancellationToken cancellationToken)
    {
        var found = await datasets.ReadableAsync([command.Dataset], cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            return TemplateGroups.DatasetNotFound;
        }

        var kind = command.Request.Kind;
        if (kind is not null && !ArtifactKinds.All.Contains(kind, StringComparer.Ordinal))
        {
            return new ValidationError([new("kind", $"The kind is one of {string.Join(", ", ArtifactKinds.All)}.")], CompilationErrors.Invalid);
        }

        // Each kind is compiled again with the group and model of its last run, or of the change that waits for one.
        var lastRuns = await context.Runs.AsNoTracking().Where(run => run.DatasetId == command.Dataset && (kind == null || run.Kind == kind))
            .GroupBy(run => run.Kind).Select(group => group.OrderByDescending(run => run.StartedAt).Select(run => new { run.Kind, run.TemplateGroupId, run.ChatModel }).First())
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var waiting = await context.Backlog.AsNoTracking().Where(item => item.DatasetId == command.Dataset && (kind == null || item.Kind == kind))
            .Select(item => new { item.Kind, item.TemplateGroupId, item.ChatModel }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var compiled = lastRuns.Select(run => (run.Kind, run.TemplateGroupId, run.ChatModel)).Concat(waiting.Select(item => (item.Kind, item.TemplateGroupId, item.ChatModel)))
            .GroupBy(entry => entry.Kind, StringComparer.Ordinal).Select(group => group.First()).ToList();
        var documentKinds = await context.Artifacts.AsNoTracking().Where(artifact => artifact.DatasetId == command.Dataset && artifact.DocumentId != null && (kind == null || artifact.Kind == kind))
            .Select(artifact => artifact.Kind).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (compiled.Count == 0)
        {
            return new ValidationError([new("kind", documentKinds.Count == 0 ? "The dataset has no compiled artifacts to regenerate." : "The dataset's artifacts were compiled before any run was recorded; ingest a document again to compile them.")], CompilationErrors.Invalid);
        }

        var now = clock.GetUtcNow();
        foreach (var (entryKind, group, model) in compiled)
        {
            await backlog.EnqueueAsync(found[0].Workspace, command.Dataset, command.Request.Document, entryKind, group, model, BacklogReasons.Manual, now, cancellationToken).ConfigureAwait(false);
        }

        return new RegenerateArtifactsResponse(compiled.Count);
    }
}

/// <summary>
/// A document deleted (FR-KC-024): its document-scope artifacts go at once, and each dataset-scope kind of the dataset is
/// queued to take its contributions out.
/// </summary>
internal sealed class DocumentsDeletedHandler(CompilationDbContext context, CompilerRegistry registry, ArtifactStore artifacts, BacklogStore backlog, TimeProvider clock) : IIntegrationEventHandler<DocumentsDeleted>
{
    public const string Consumer = "compilation.documents-deleted";

    public async Task<Result> HandleAsync(DocumentsDeleted integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var kinds = await context.Runs.AsNoTracking().Where(run => run.DatasetId == integrationEvent.DatasetId)
            .GroupBy(run => run.Kind).Select(group => group.OrderByDescending(run => run.StartedAt).Select(run => new { run.Kind, run.TemplateGroupId, run.ChatModel }).First())
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // A document-scope kind lost the document's artifacts with them; a dataset-scope one compiles its removal.
        kinds = [.. kinds.Where(kind => registry.Find(kind.Kind)?.Descriptor.Scope == Abstractions.Documents.CompilationScope.Dataset)];
        var now = clock.GetUtcNow();
        foreach (var document in integrationEvent.DocumentIds)
        {
            await artifacts.RemoveDocumentAsync(integrationEvent.DatasetId, document, cancellationToken).ConfigureAwait(false);
            foreach (var kind in kinds)
            {
                await backlog.EnqueueAsync(integrationEvent.WorkspaceId, integrationEvent.DatasetId, document, kind.Kind, kind.TemplateGroupId, kind.ChatModel, BacklogReasons.Removed, now, cancellationToken).ConfigureAwait(false);
            }
        }

        // The inbox saves the consumer's changes with its record.
        return Result.Success();
    }
}
