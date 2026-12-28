using Microsoft.EntityFrameworkCore;
using Npgsql;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;
using SortField = PrismRag.Infrastructure.Api.SortField;

namespace PrismRag.Knowledge.Application;

/// <summary>A dataset with the entity tag of the version that was read.</summary>
internal sealed record VersionedDataset(DatasetDto Dataset, uint Version);

internal sealed record CreateDatasetCommand(TenantId Workspace, CreateDatasetRequest Request) : ICommand<VersionedDataset>;

internal sealed record UpdateDatasetCommand(TenantId Workspace, DatasetId Dataset, UpdateDatasetRequest Request, uint IfMatch) : ICommand<VersionedDataset>;

internal sealed record DeleteDatasetCommand(TenantId Workspace, DatasetId Dataset) : ICommand<bool>;

internal sealed record GetDatasetQuery(TenantId Workspace, DatasetId Dataset) : IQuery<VersionedDataset>;

internal sealed record GetDatasetStatsQuery(TenantId Workspace, DatasetId Dataset) : IQuery<DatasetStats>;

/// <summary>A page of the datasets the caller can see: their own, and those shared with the workspace.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Search">Part of a name to look for, ignoring case.</param>
/// <param name="Page">The paging: <c>sort</c> by <c>name</c>, <c>createdAt</c> or <c>updatedAt</c>, the newest first by default.</param>
internal sealed record ListDatasetsQuery(TenantId Workspace, string? Search, PageRequest Page) : IQuery<Page<DatasetDto>>;

/// <summary>What the handlers share: the view of a dataset, finding one, and the errors that recur.</summary>
internal static class Datasets
{
    public static Error NotFound { get; } = Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no dataset with this id in the workspace, or you cannot see it.");

    public static Error NameTaken(string name) =>
        new ValidationError([new("name", $"You have a dataset named '{name.Trim()}' already.")], KnowledgeErrors.DatasetNameTaken);

    /// <summary>The template a dataset is created with when none is given.</summary>
    public const string DefaultTemplate = "builtin/general@1";

    public static DatasetDto ToDto(Dataset dataset, IReadOnlyList<string> templates) => new(
        dataset.Id,
        dataset.Name,
        dataset.Description,
        dataset.Language,
        dataset.SharingScope.ToWireName(),
        dataset.OwnerSubject,
        dataset.EmbeddingModel,
        dataset.EmbeddingDimensions,
        dataset.Priority,
        templates,
        dataset.Settings,
        dataset.Stats,
        dataset.CreatedAt,
        dataset.UpdatedAt)
    { IsTagSource = dataset.IsTagSource };

    public static async Task<VersionedDataset> VersionedAsync(KnowledgeDbContext context, Dataset dataset, CancellationToken cancellationToken)
    {
        var pins = await PinsAsync(context, [dataset.Id], cancellationToken).ConfigureAwait(false);
        return new(ToDto(dataset, pins.GetValueOrDefault(dataset.Id, [])), ConcurrencyToken.Of(context, dataset) ?? 0);
    }

    /// <summary>The datasets' pins, in order, as pinned.</summary>
    public static async Task<Dictionary<DatasetId, IReadOnlyList<string>>> PinsAsync(KnowledgeDbContext context, IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        var ids = datasets.Distinct().ToList();
        var pins = await context.DatasetTemplatePins.AsNoTracking().Where(pin => ids.Contains(pin.DatasetId))
            .Select(pin => new { pin.DatasetId, pin.Position, pin.Reference })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return pins.GroupBy(pin => pin.DatasetId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.OrderBy(pin => pin.Position).Select(pin => pin.Reference)]);
    }

    /// <summary>The datasets as the API shows them, with their pins.</summary>
    public static async Task<List<DatasetDto>> ToDtosAsync(KnowledgeDbContext context, IReadOnlyList<Dataset> datasets, CancellationToken cancellationToken)
    {
        var pins = await PinsAsync(context, [.. datasets.Select(dataset => dataset.Id)], cancellationToken).ConfigureAwait(false);
        return [.. datasets.Select(dataset => ToDto(dataset, pins.GetValueOrDefault(dataset.Id, [])))];
    }

    public static ResourceRef Reference(Dataset dataset) =>
        new(dataset.TenantId, DatasetRefResolver.Kind, dataset.Id.ToString(), dataset.OwnerSubject, dataset.SharingScope);

    public static Task<Dataset?> FindAsync(KnowledgeDbContext context, DatasetId id, CancellationToken cancellationToken) =>
        context.Datasets.Live().FirstOrDefaultAsync(dataset => dataset.Id == id, cancellationToken);

    /// <summary>The unique index of the names, which a request that raced another's answers with.</summary>
    public static bool IsNameConflict(DbUpdateException failure) =>
        failure.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ix_datasets_owner_name" };

    /// <summary>The embedding model and the dimensions of its vectors: the one named, or the deployment's default (FR-DS-002).</summary>
    public static async Task<Result<(string Model, int Dimensions)>> EmbeddingModelAsync(IModelResolver models, string? named, CancellationToken cancellationToken)
    {
        if (named is not null && !ModelTarget.IsValid(named))
        {
            return new ValidationError([new("embeddingModel", "Write the model as a target: route:<name>, default:embedding, connection/model or model@instance@provider.")], ModelErrorCodes.TargetInvalid);
        }

        ModelFacts facts;
        try
        {
            facts = await models.DescribeAsync(named, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelUnavailableException failure)
        {
            return failure.Error;
        }

        if (!facts.Descriptor.Capabilities.HasFlag(ModelCapabilities.Embedding))
        {
            return Error.Unprocessable(ModelErrorCodes.CapabilityMissing, $"{facts.Reference} is not an embedding model.");
        }

        // The model layer gives every embedding model its dimensions; a dataset refuses a model without them all the same.
        return (facts.Reference, facts.Dimensions.GetValueOrDefault());
    }

    public static Result<SharingScope?> ScopeOf(string? text) =>
        text is null ? (SharingScope?)null : SharingScopes.Parse(text).Map(scope => (SharingScope?)scope);
}

internal sealed class CreateDatasetHandler(KnowledgeDbContext context, IKnowledgeContext workspace, IModelResolver models, DatasetTemplates templates, TimeProvider timeProvider) : ICommandHandler<CreateDatasetCommand, VersionedDataset>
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
            request.Settings,
            timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        // The dataset and its pins are written together: a dataset never exists without a template to ingest with.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        context.Datasets.Add(created.Value);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException failure) when (Datasets.IsNameConflict(failure))
        {
            return Datasets.NameTaken(request.Name);
        }

        var pinned = await templates.SetAsync(created.Value, request.Templates is { Count: > 0 } named ? named : [Datasets.DefaultTemplate], cancellationToken).ConfigureAwait(false);
        if (pinned.IsFailure)
        {
            return pinned.Error;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await Datasets.VersionedAsync(context, created.Value, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class UpdateDatasetHandler(KnowledgeDbContext context, IKnowledgeAuthorizer permissions, IModelResolver models, EmbeddingCompatibilityChecker checker, TimeProvider timeProvider) : ICommandHandler<UpdateDatasetCommand, VersionedDataset>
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

        var updated = dataset.Update(request.Name, request.Description, request.Language, scope.Value, request.Priority, request.Settings, now);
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

        return await Datasets.VersionedAsync(context, dataset, cancellationToken).ConfigureAwait(false);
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
            ? await Datasets.VersionedAsync(context, dataset, cancellationToken).ConfigureAwait(false)
            : Datasets.NotFound;
}

internal sealed class GetDatasetStatsHandler(KnowledgeDbContext context) : IQueryHandler<GetDatasetStatsQuery, DatasetStats>
{
    public async Task<Result<DatasetStats>> HandleAsync(GetDatasetStatsQuery query, CancellationToken cancellationToken) =>
        await Datasets.FindAsync(context, query.Dataset, cancellationToken).ConfigureAwait(false) is { } dataset
            ? dataset.Stats
            : Datasets.NotFound;
}

internal sealed class ListDatasetsHandler(KnowledgeDbContext context, IKnowledgeAuthorizer permissions) : IQueryHandler<ListDatasetsQuery, Page<DatasetDto>>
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
            await Datasets.ToDtosAsync(context, [.. rows.Take(page.Limit)], cancellationToken).ConfigureAwait(false),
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
internal sealed record DatasetPurgeJob(TenantId Workspace, DatasetId Dataset) : IJobPayload<DatasetPurgeJob>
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

    public static JobEnvelope Envelope(TenantId workspace, DatasetId dataset, IdFactory ids) => new()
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
/// The index records of an erased tenant's datasets, live or deleted, removed by their scope when the tenant's erasure
/// runs (L09, section 9; C6.5). The erasure runs in the tenant's scope, so the datasets read are that tenant's; its rows
/// are still there to read, as the index goes first, and go later with the module's rows. Then the records of datasets no
/// row names any more, in every chunk collection, as the store counts them by dataset (C7.2), so that the completeness
/// check, which looks for them too, finds nothing left.
/// </summary>
internal sealed class KnowledgeIndexEraser(KnowledgeDbContext context, ISearchIndexProvider search) : ITenantDataEraser
{
    public string Name => "knowledge.index";

    public string Module => "knowledge";

    public TenantDataStore Store => TenantDataStore.Index;

    public async Task<long> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var datasets = await context.Datasets.Where(dataset => dataset.TenantId == tenant)
            .Select(dataset => new { dataset.Id, dataset.EmbeddingDimensions }).ToListAsync(cancellationToken).ConfigureAwait(false);
        long removed = 0;
        foreach (var group in datasets.GroupBy(dataset => dataset.EmbeddingDimensions))
        {
            if (!await CollectionExistsAsync(group.Key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var index = search.GetIndex(CollectionName.Chunks(group.Key));
            foreach (var dataset in group)
            {
                removed += await index.DeleteAsync(new IndexScope(tenant, dataset.Id), Filter.Eq(IndexFields.DatasetId, dataset.Id.ToString()), cancellationToken).ConfigureAwait(false);
            }
        }

        return removed + (await TenantSearchRecords.EraseAsync(search, TenantSearchRecords.Chunks, tenant, cancellationToken).ConfigureAwait(false) ?? 0);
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
