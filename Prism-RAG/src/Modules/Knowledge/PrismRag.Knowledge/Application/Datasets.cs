using Microsoft.EntityFrameworkCore;
using Npgsql;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;
using SortField = PrismRag.Infrastructure.Api.SortField;

namespace PrismRag.Knowledge.Application;

/// <summary>A dataset with the entity tag of the version that was read.</summary>
internal sealed record VersionedDataset(DatasetDto Dataset, uint Version);

internal sealed record CreateDatasetCommand(WorkspaceId Workspace, CreateDatasetRequest Request) : ICommand<VersionedDataset>;

internal sealed record UpdateDatasetCommand(WorkspaceId Workspace, DatasetId Dataset, UpdateDatasetRequest Request, uint IfMatch) : ICommand<VersionedDataset>;

internal sealed record DeleteDatasetCommand(WorkspaceId Workspace, DatasetId Dataset) : ICommand<bool>;

internal sealed record GetDatasetQuery(WorkspaceId Workspace, DatasetId Dataset) : IQuery<VersionedDataset>;

internal sealed record GetDatasetStatsQuery(WorkspaceId Workspace, DatasetId Dataset) : IQuery<DatasetStats>;

/// <summary>A page of the datasets the caller can see: their own, and those shared with the workspace.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Search">Part of a name to look for, ignoring case.</param>
/// <param name="Page">The paging: <c>sort</c> by <c>name</c>, <c>createdAt</c> or <c>updatedAt</c>, the newest first by default.</param>
internal sealed record ListDatasetsQuery(WorkspaceId Workspace, string? Search, PageRequest Page) : IQuery<Page<DatasetDto>>;

/// <summary>What the handlers share: the view of a dataset, finding one, and the errors that recur.</summary>
internal static class Datasets
{
    public static Error NotFound { get; } = Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");

    public static Error NameTaken(string name) =>
        new ValidationError([new("name", $"You have a dataset named '{name.Trim()}' already.")], KnowledgeErrors.DatasetNameTaken);

    public static DatasetDto ToDto(Dataset dataset) => new(
        dataset.Id,
        dataset.Name,
        dataset.Description,
        dataset.Language,
        dataset.SharingScope.ToWireName(),
        dataset.OwnerUserId,
        dataset.EmbeddingModel,
        dataset.EmbeddingDimensions,
        dataset.Priority,
        dataset.ParsingMode,
        dataset.Stats,
        dataset.CreatedAt,
        dataset.UpdatedAt)
    { IsTagSource = dataset.IsTagSource };

    public static VersionedDataset Versioned(KnowledgeDbContext context, Dataset dataset) =>
        new(ToDto(dataset), ConcurrencyToken.Of(context, dataset) ?? 0);

    public static ResourceRef Reference(Dataset dataset) =>
        new(dataset.WorkspaceId, DatasetRefResolver.Kind, dataset.Id.ToString(), dataset.OwnerUserId, dataset.SharingScope);

    public static Task<Dataset?> FindAsync(KnowledgeDbContext context, DatasetId id, CancellationToken cancellationToken) =>
        context.Datasets.Live().FirstOrDefaultAsync(dataset => dataset.Id == id, cancellationToken);

    /// <summary>The unique index of the names, which a request that raced another's answers with.</summary>
    public static bool IsNameConflict(DbUpdateException failure) =>
        failure.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ix_datasets_owner_name" };

    /// <summary>The embedding model and the dimensions of its vectors: the one named, or the workspace's default (FR-DS-002).</summary>
    public static async Task<Result<(string Model, int Dimensions)>> EmbeddingModelAsync(IModelResolver models, string? named, CancellationToken cancellationToken)
    {
        ModelRef reference;
        if (named is null)
        {
            try
            {
                reference = await models.ResolveDefaultAsync(ModelCapabilities.Embedding, cancellationToken).ConfigureAwait(false);
            }
            catch (ModelResolutionException failure)
            {
                return failure.Error;
            }
        }
        else if (!ModelRef.TryParse(named, out reference))
        {
            return new ValidationError([new("embeddingModel", "Write the model as model@instance@provider, such as text-embedding-3-small@main@openai.")], ModelsErrorCodes.ReferenceInvalid);
        }

        ModelDescriptor descriptor;
        try
        {
            descriptor = await models.DescribeAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error;
        }

        if (!descriptor.Capabilities.HasFlag(ModelCapabilities.Embedding))
        {
            return Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{reference} is not an embedding model.");
        }

        // The Models module gives every embedding model its dimensions; a dataset refuses a model without them all the same.
        return (reference.ToString(), descriptor.EmbeddingDimensions.GetValueOrDefault());
    }

    public static Result<SharingScope?> ScopeOf(string? text) =>
        text is null ? (SharingScope?)null : SharingScopes.Parse(text).Map(scope => (SharingScope?)scope);
}

internal sealed class CreateDatasetHandler(KnowledgeDbContext context, IWorkspaceContext workspace, IModelResolver models, IEnumerable<IPipelineVersionDirectory> pipelines, TimeProvider timeProvider) : ICommandHandler<CreateDatasetCommand, VersionedDataset>
{
    public async Task<Result<VersionedDataset>> HandleAsync(CreateDatasetCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (workspace.User is not { } owner)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A dataset is created by a user.");
        }

        var scope = Datasets.ScopeOf(request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        var resolved = ParsingModeDefaults.Resolve(request.Template, request.Parser, request.Chunker, request.Indexer, enrichment: request.Enrichment);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var mode = await PipelinePins.ApplyAsync(resolved.Value, request.PipelineVersionId, null, pipelines, cancellationToken).ConfigureAwait(false);
        if (mode.IsFailure)
        {
            return mode.Error;
        }

        var embedding = await Datasets.EmbeddingModelAsync(models, request.EmbeddingModel, cancellationToken).ConfigureAwait(false);
        if (embedding.IsFailure)
        {
            return embedding.Error;
        }

        var created = Dataset.Create(
            DatasetId.New(new IdFactory(timeProvider)),
            command.Workspace,
            owner,
            request.Name,
            request.Description,
            request.Language,
            scope.Value ?? SharingScope.Private,
            embedding.Value.Model,
            embedding.Value.Dimensions,
            request.Priority,
            mode.Value,
            timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Datasets.Add(created.Value);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException failure) when (Datasets.IsNameConflict(failure))
        {
            return Datasets.NameTaken(request.Name);
        }

        return Datasets.Versioned(context, created.Value);
    }
}

internal sealed class UpdateDatasetHandler(KnowledgeDbContext context, IPermissionService permissions, IModelResolver models, EmbeddingCompatibilityChecker checker, IEnumerable<IPipelineVersionDirectory> pipelines, TimeProvider timeProvider) : ICommandHandler<UpdateDatasetCommand, VersionedDataset>
{
    public async Task<Result<VersionedDataset>> HandleAsync(UpdateDatasetCommand command, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, command.Dataset, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        // The update applies only to the version the caller read: a dataset changed since, read or not, fails it.
        context.Entry(dataset).Property(ConcurrencyToken.PropertyName).OriginalValue = command.IfMatch;

        var request = command.Request;
        var scope = Datasets.ScopeOf(request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        // Sharing a dataset, or making it private again, is its owner's or the workspace's owners' and admins' (design document 07, section 3).
        if (scope.Value is { } newScope && newScope != dataset.SharingScope)
        {
            var allowed = await permissions.EnsureAsync(Permission.Delete, Datasets.Reference(dataset), cancellationToken).ConfigureAwait(false);
            if (allowed.IsFailure)
            {
                return allowed.Error;
            }
        }

        ParsingMode? mode = null;
        if (request.Template is not null || request.Parser is not null || request.Chunker is not null || request.Indexer is not null || request.Enrichment is not null || request.PipelineVersionId is not null)
        {
            var resolved = ParsingModeDefaults.Resolve(request.Template, request.Parser, request.Chunker, request.Indexer, dataset.ParsingMode, request.Enrichment);
            if (resolved.IsFailure)
            {
                return resolved.Error;
            }

            var pinned = await PipelinePins.ApplyAsync(resolved.Value, request.PipelineVersionId, dataset.ParsingMode.PipelineVersionId, pipelines, cancellationToken).ConfigureAwait(false);
            if (pinned.IsFailure)
            {
                return pinned.Error;
            }

            mode = pinned.Value;
        }

        var now = timeProvider.GetUtcNow();
        if (request.EmbeddingModel is not null && request.EmbeddingModel != dataset.EmbeddingModel)
        {
            var embedding = await Datasets.EmbeddingModelAsync(models, request.EmbeddingModel, cancellationToken).ConfigureAwait(false);
            if (embedding.IsFailure)
            {
                return embedding.Error;
            }

            // A dataset with chunks changes only to a model that passes the compatibility check, and keeps its vectors (FR-DS-003).
            EmbeddingCompatibility? check = null;
            if (dataset.Stats.Chunks > 0)
            {
                var checkedModel = await checker.CheckAsync(dataset, embedding.Value.Model, embedding.Value.Dimensions, cancellationToken).ConfigureAwait(false);
                if (checkedModel.IsFailure)
                {
                    return checkedModel.Error;
                }

                check = checkedModel.Value;
            }

            var changed = dataset.ChangeEmbeddingModel(embedding.Value.Model, embedding.Value.Dimensions, check, now);
            if (changed.IsFailure)
            {
                return changed.Error;
            }
        }

        var updated = dataset.Update(request.Name, request.Description, request.Language, scope.Value, request.Priority, mode, now);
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
            return Error.PreconditionFailed(EntityTags.Stale, "The dataset changed since you read it. Read it again and repeat the change.");
        }
        catch (DbUpdateException failure) when (Datasets.IsNameConflict(failure))
        {
            return Datasets.NameTaken(dataset.Name);
        }

        return Datasets.Versioned(context, dataset);
    }
}

internal sealed class DeleteDatasetHandler(KnowledgeDbContext context, IJobScheduler jobs, TimeProvider timeProvider) : ICommandHandler<DeleteDatasetCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteDatasetCommand command, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, command.Dataset, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        // The dataset is gone at once; its contents go in the background, with the change or not at all (FR-DS-009).
        dataset.Delete(timeProvider.GetUtcNow());
        jobs.Schedule(context, DatasetPurgeJob.Envelope(command.Workspace, dataset.Id, new IdFactory(timeProvider)));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class GetDatasetHandler(KnowledgeDbContext context) : IQueryHandler<GetDatasetQuery, VersionedDataset>
{
    public async Task<Result<VersionedDataset>> HandleAsync(GetDatasetQuery query, CancellationToken cancellationToken) =>
        await Datasets.FindAsync(context, query.Dataset, cancellationToken).ConfigureAwait(false) is { } dataset
            ? Datasets.Versioned(context, dataset)
            : Datasets.NotFound;
}

internal sealed class GetDatasetStatsHandler(KnowledgeDbContext context) : IQueryHandler<GetDatasetStatsQuery, DatasetStats>
{
    public async Task<Result<DatasetStats>> HandleAsync(GetDatasetStatsQuery query, CancellationToken cancellationToken) =>
        await Datasets.FindAsync(context, query.Dataset, cancellationToken).ConfigureAwait(false) is { } dataset
            ? dataset.Stats
            : Datasets.NotFound;
}

internal sealed class ListDatasetsHandler(KnowledgeDbContext context, IPermissionService permissions) : IQueryHandler<ListDatasetsQuery, Page<DatasetDto>>
{
    /// <summary>The fields a list may be sorted by.</summary>
    public static IReadOnlyList<string> SortFields { get; } = ["name", "createdAt", "updatedAt"];

    public async Task<Result<Page<DatasetDto>>> HandleAsync(ListDatasetsQuery query, CancellationToken cancellationToken)
    {
        var page = query.Page;
        if (page.Sort.FirstOrDefault(field => !SortFields.Contains(field.Field, StringComparer.Ordinal)) is { } unknown)
        {
            return new ValidationError([new("sort", $"A list of datasets is sorted by {string.Join(", ", SortFields)}, not '{unknown.Field}'.")]);
        }

        var visible = await ReadableDatasets.FilterAsync(permissions, context.Datasets.Live(), cancellationToken).ConfigureAwait(false);
        if (query.Search is { Length: > 0 } search)
        {
            var key = Dataset.Normalise(search);
            visible = visible.Where(dataset => dataset.NameKey.Contains(key));
        }

        // The newest first by default; the cursor is the position of the next page.
        var ordered = Order(visible, page.Sort.Count > 0 ? page.Sort : [new SortField("createdAt", Descending: true)]);
        var offset = page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(decoded.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await ordered.Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<DatasetDto>(
            [.. rows.Take(page.Limit).Select(Datasets.ToDto)],
            rows.Count > page.Limit ? Cursors.Encode("at:" + (offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            page.IncludeTotal ? await visible.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }

    private static IQueryable<Dataset> Order(IQueryable<Dataset> source, IReadOnlyList<SortField> sort)
    {
        IOrderedQueryable<Dataset>? ordered = null;
        foreach (var field in sort)
        {
            ordered = field.Field switch
            {
                "name" => By(ordered, field.Descending, dataset => dataset.NameKey),
                "createdAt" => By(ordered, field.Descending, dataset => dataset.CreatedAt),
                _ => By(ordered, field.Descending, dataset => dataset.UpdatedAt),
            };
        }

        // The id last, so that rows equal in every sort key keep one order from page to page.
        return ordered!.ThenBy(dataset => dataset.Id);

        IOrderedQueryable<Dataset> By<TKey>(IOrderedQueryable<Dataset>? before, bool descending, System.Linq.Expressions.Expression<Func<Dataset, TKey>> key) =>
            (before, descending) switch
            {
                (null, false) => source.OrderBy(key),
                (null, true) => source.OrderByDescending(key),
                (_, false) => before.ThenBy(key),
                _ => before.ThenByDescending(key),
            };
    }
}

/// <summary>The purge of a deleted dataset, which its deletion schedules (FR-DS-009).</summary>
internal sealed record DatasetPurgeJob(WorkspaceId Workspace, DatasetId Dataset) : IJobPayload<DatasetPurgeJob>
{
    /// <summary>The queue the purge runs in: the one the ingestion workers serve, as they own a dataset's index records.</summary>
    public const string Queue = "ingestion";

    private const string DatasetKey = "dataset";

    public static string JobType => "knowledge.dataset_purge";

    public static DatasetPurgeJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new DatasetPurgeJob(
            envelope.Workspace.GetValueOrDefault(),
            DatasetId.Parse(envelope.Routing[DatasetKey]));
    }

    public static JobEnvelope Envelope(WorkspaceId workspace, DatasetId dataset, IdFactory ids) => new()
    {
        JobId = ids.NewGuid().ToString("N"),
        Queue = Queue,
        JobType = JobType,
        Workspace = workspace,
        FairShareKey = workspace.ToString(),
        Routing = new Dictionary<string, string> { [DatasetKey] = dataset.ToString() },
    };
}

/// <summary>
/// Purges a deleted dataset: its index records, then its row. Each step can run again, so a purge that stopped half way
/// finishes on its next attempt, and one that already finished does nothing. Its documents and their blobs join the
/// purge with them (WP-3.2).
/// </summary>
internal sealed class DatasetPurgeJobHandler(KnowledgeDbContext context, ISearchIndexProvider search, DocumentRemover documents) : IJobHandler<DatasetPurgeJob>
{
    public async Task<JobOutcome> HandleAsync(DatasetPurgeJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var dataset = await context.Datasets.FirstOrDefaultAsync(candidate => candidate.Id == payload.Dataset, cancellationToken).ConfigureAwait(false);
        if (dataset is null)
        {
            return JobOutcome.Completed;
        }

        if (dataset.DeletedAt is null)
        {
            return JobOutcome.Fail($"The dataset {payload.Dataset} is not deleted; only a deleted dataset is purged.");
        }

        // A dimension no record was ever written in has no collection, and nothing to remove.
        if (await CollectionExistsAsync(dataset.EmbeddingDimensions, cancellationToken).ConfigureAwait(false))
        {
            await search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions))
                .DeleteAsync(new IndexScope(payload.Workspace, payload.Dataset), Filter.Eq(IndexFields.DatasetId, payload.Dataset.ToString()), cancellationToken)
                .ConfigureAwait(false);
        }

        // Its documents go with their references to their blobs, which the collector removes once nothing refers to them.
        var held = await context.Documents.Where(document => document.DatasetId == dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        await documents.RemoveAsync(dataset, held, cancellationToken).ConfigureAwait(false);
        context.Datasets.Remove(dataset);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    private async Task<bool> CollectionExistsAsync(int dimensions, CancellationToken cancellationToken)
    {
        try
        {
            await search.GetStatsAsync(CollectionName.Chunks(dimensions), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PermanentPortException)
        {
            return false;
        }
    }
}

/// <summary>
/// The index records of a deleted workspace's datasets, live or deleted, removed by their scope when the workspace's
/// deletion job runs (design document 02, section 11). The job runs in the workspace's scope, so the datasets read are
/// that workspace's; its rows and blobs go after this, by the job itself.
/// </summary>
internal sealed class KnowledgeIndexEraser(KnowledgeDbContext context, ISearchIndexProvider search) : IWorkspaceDataEraser
{
    public string Name => "knowledge.index";

    public async Task EraseAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        var datasets = await context.Datasets.Where(dataset => dataset.WorkspaceId == workspace)
            .Select(dataset => new { dataset.Id, dataset.EmbeddingDimensions }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var group in datasets.GroupBy(dataset => dataset.EmbeddingDimensions))
        {
            if (!await CollectionExistsAsync(group.Key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var index = search.GetIndex(CollectionName.Chunks(group.Key));
            foreach (var dataset in group)
            {
                await index.DeleteAsync(new IndexScope(workspace, dataset.Id), Filter.Eq(IndexFields.DatasetId, dataset.Id.ToString()), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> CollectionExistsAsync(int dimensions, CancellationToken cancellationToken)
    {
        try
        {
            await search.GetStatsAsync(CollectionName.Chunks(dimensions), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PermanentPortException)
        {
            return false;
        }
    }
}

/// <summary>
/// A dataset's pinned pipeline version (FR-DS-006): one asked for must be a published version the caller may select; the
/// empty id unpins; none asked for keeps the one pinned before, whatever else of the parsing mode changes.
/// </summary>
internal static class PipelinePins
{
    public static async Task<Result<ParsingMode>> ApplyAsync(ParsingMode mode, Guid? requested, Guid? current, IEnumerable<IPipelineVersionDirectory> directories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(directories);
        if (requested is not { } version)
        {
            return mode with { PipelineVersionId = current };
        }

        if (version == Guid.Empty)
        {
            return mode with { PipelineVersionId = null };
        }

        foreach (var directory in directories)
        {
            if (await directory.SelectableAsync(version, cancellationToken).ConfigureAwait(false))
            {
                return mode with { PipelineVersionId = version };
            }
        }

        return Error.NotFound(KnowledgeErrors.PipelineVersionNotFound, $"There is no published pipeline version {version} you may use. Publish the pipeline, or ask its owner to share it.");
    }
}
