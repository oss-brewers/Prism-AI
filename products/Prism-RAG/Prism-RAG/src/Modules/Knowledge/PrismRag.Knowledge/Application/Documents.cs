using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;
using SortField = PrismRag.Infrastructure.Api.SortField;

namespace PrismRag.Knowledge.Application;

/// <summary>The limits of uploads (FR-FILE-002), under <c>Prism:Rag:Knowledge:Uploads</c>.</summary>
internal sealed class UploadOptions
{
    public const string Section = "Prism:Rag:Knowledge:Uploads";

    /// <summary>The largest file: 1 GiB.</summary>
    public long MaxFileBytes { get; set; } = 1L << 30;

    /// <summary>The most files one request may hold.</summary>
    public int MaxFilesPerRequest { get; set; } = 32;

    /// <summary>The extensions a file may have, with their dot; every type the sniffer knows when empty.</summary>
    public List<string> AllowedExtensions { get; } = [];

    /// <summary>
    /// The most entries a container (a Word, Excel or PowerPoint document, an e-book) and the containers nested in it may
    /// hold together (WP-9.10, archive bombs).
    /// </summary>
    public int MaxArchiveEntries { get; set; } = 10_000;

    /// <summary>The most bytes a container and the containers nested in it may expand to: 2 GiB.</summary>
    public long MaxArchiveExpandedBytes { get; set; } = 2L << 30;

    /// <summary>How many times its compressed size an entry of a container, or the container whole, may expand to, once past 1 MiB.</summary>
    public int MaxCompressionRatio { get; set; } = 200;

    /// <summary>How deeply containers may nest: a document is 1, a workbook embedded in it 2.</summary>
    public int MaxArchiveDepth { get; set; } = 3;

    /// <summary>The most pixels an uploaded image may declare in its header, read before anything decodes it: 100 million (image bombs).</summary>
    public long MaxImagePixels { get; set; } = 100_000_000;

    public bool Allows(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return MediaTypeSniffer.ByExtension.ContainsKey(extension)
            && (AllowedExtensions.Count == 0 || AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>One file of an upload, as the endpoint reads it from the request.</summary>
/// <param name="FileName">The name the client gave.</param>
/// <param name="Content">The content, read once, in order.</param>
internal sealed record UploadedFile(string FileName, Stream Content);

/// <summary>
/// Stores uploaded files and makes them documents (FR-ING-001, FR-FILE-002, 004). Each file streams to the blob store
/// while it is hashed and counted, never held whole in memory; identical content shares one blob. An upload is one
/// change: a file that fails leaves no document and no blob of the request behind.
/// </summary>
internal sealed class DocumentUploader(KnowledgeDbContext context, IBlobStore blobs, ContentStore store, IKnowledgeContext workspace, IOptions<UploadOptions> options, TimeProvider timeProvider, IUsageSink? usage = null)
{
    /// <param name="datasetId"></param>

    /// <param name="files"></param>
    /// <param name="autoParse"></param>    /// <param name="expectedSha256">The SHA-256 the content must have, as a resumable upload gives it; null to take what arrives.</param>
    /// <param name="cancellationToken"></param>
    public async Task<Result<IReadOnlyList<DocumentDto>>> UploadAsync(DatasetId datasetId, IAsyncEnumerable<UploadedFile> files, bool autoParse, string? expectedSha256, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var limits = options.Value;
        var ids = new IdFactory(timeProvider);
        var created = new List<Document>();
        var written = new List<BlobKey>();
        try
        {
            await foreach (var file in files.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (created.Count == limits.MaxFilesPerRequest)
                {
                    return new ValidationError([new("files", $"Upload at most {limits.MaxFilesPerRequest} files at a time.")], DocumentErrorCodes.TooManyFiles);
                }

                var stored = await store.StoreAsync(dataset.WorkspaceId, file, limits, ids, written, expectedSha256, ContentStore.UploadSource, cancellationToken).ConfigureAwait(false);
                if (stored.IsFailure)
                {
                    return stored.Error;
                }

                var document = Document.Create(DocumentId.New(ids), dataset.WorkspaceId, dataset.Id, stored.Value, file.FileName, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow());
                if (document.IsFailure)
                {
                    return document.Error;
                }

                context.Documents.Add(document.Value);
                created.Add(document.Value);
            }

            if (created.Count == 0)
            {
                return new ValidationError([new("files", "Send at least one file, as a part of a multipart/form-data body.")], DocumentErrorCodes.NoFiles);
            }

            var bytes = created.Sum(document => document.SizeBytes);
            dataset.RecordUpload([.. created.Select(document => document.Id)], bytes, autoParse, timeProvider.GetUtcNow());
            await SaveAsync(dataset, created.Count, bytes, cancellationToken).ConfigureAwait(false);
            written.Clear();
            await UploadUsage.RecordAsync(usage, created, workspace.User, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return created.Select(Documents.ToDto).ToList();
        }
        catch (BadHttpRequestException failure) when (failure.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, failure.Message);
        }
        catch (IOException) when (!cancellationToken.IsCancellationRequested)
        {
            // A multipart body that is malformed or ends early holds no file to keep.
            return new ValidationError([new("files", "The multipart body is malformed or ended before its files did.")], DocumentErrorCodes.NoFiles);
        }
        finally
        {
            // Whatever this request wrote but did not keep goes again.
            foreach (var key in written)
            {
                await blobs.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Saves the upload. Ingestion counts each document's chunks in the dataset's row while uploads count their documents
    /// in it, so the row may have changed since the upload read it (WP-9.9, the load suite): the upload's counts are then
    /// added to what the row holds now and the save is tried again. Its documents, and the events the outbox took from the
    /// dataset, stay as they were added. A conflict on any other row is not this one, and is thrown.
    /// </summary>
    private async Task SaveAsync(Dataset dataset, int documents, long bytes, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException conflict) when (attempt < MaximumSaveAttempts && conflict.Entries.All(entry => ReferenceEquals(entry.Entity, dataset)))
            {
                var entry = context.Entry(dataset);
                if (await entry.GetDatabaseValuesAsync(cancellationToken).ConfigureAwait(false) is not { } current)
                {
                    throw;
                }

                var stored = current.GetValue<DatasetStats>(nameof(Dataset.Stats));
                entry.OriginalValues.SetValues(current);
                entry.CurrentValues.SetValues(current);
                entry.Property(item => item.Stats).CurrentValue = stored with { Documents = stored.Documents + documents, Bytes = stored.Bytes + bytes };
            }
        }
    }

    private const int MaximumSaveAttempts = 5;
}

/// <summary>The bytes already read for sniffing, then the rest of the stream.</summary>
internal sealed class PrefixedStream(byte[] prefix, int prefixLength, Stream rest) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position < prefixLength)
        {
            var take = Math.Min(buffer.Length, prefixLength - _position);
            prefix.AsSpan(_position, take).CopyTo(buffer);
            _position += take;
            return take;
        }

        return rest.Read(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position < prefixLength)
        {
            return Read(buffer.Span);
        }

        return await rest.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed record GetDocumentQuery(DatasetId Dataset, DocumentId Document) : IQuery<DocumentDto>;

/// <summary>A page of a dataset's documents.</summary>
/// <param name="Dataset">The dataset.</param>
/// <param name="Search">Part of a name to look for, ignoring case.</param>
/// <param name="Status">Only documents in this state.</param>
/// <param name="Page">The paging: <c>sort</c> by <c>name</c>, <c>createdAt</c> or <c>sizeBytes</c>, the newest first by default.</param>
internal sealed record ListDocumentsQuery(DatasetId Dataset, string? Search, string? Status, PageRequest Page) : IQuery<PrismRag.Infrastructure.Api.Page<DocumentDto>>;

internal sealed record UpdateDocumentCommand(DatasetId Dataset, DocumentId Document, UpdateDocumentRequest Request) : ICommand<DocumentDto>;

internal sealed record DocumentBatchCommand(DatasetId Dataset, DocumentBatchRequest Request) : ICommand<DocumentBatchResponse>;

/// <summary>What a download serves: the blob's key, its media type and the name to offer.</summary>
internal sealed record DocumentContent(BlobKey Key, string MediaType, string FileName, long Length);

internal sealed record GetDocumentContentQuery(DatasetId Dataset, DocumentId Document) : IQuery<DocumentContent>;

/// <summary>What the document handlers share.</summary>
internal static class Documents
{
    public static Error NotFound { get; } = Error.NotFound(DocumentErrorCodes.NotFound, "There is no document with this id in the dataset.");

    public static DocumentDto ToDto(Document document) => new(
        document.Id,
        document.DatasetId,
        document.Name,
        document.MediaType,
        document.SizeBytes,
        DocumentTransitions.Name(document.Status),
        document.Enabled,
        document.ActiveGeneration,
        document.Stats,
        document.UploadedBy,
        document.CreatedAt,
        document.UpdatedAt,
        document.Overrides,
        document.Metadata.Count > 0 ? document.Metadata : null,
        document.Access is { } access ? new DocumentAccessDto(access.Source, access.Principals.Count, access.Unmapped) : null);

    public static Task<Document?> FindAsync(KnowledgeDbContext context, DatasetId dataset, DocumentId document, CancellationToken cancellationToken) =>
        context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document && candidate.DatasetId == dataset, cancellationToken);
}

internal sealed class GetDocumentHandler(KnowledgeDbContext context) : IQueryHandler<GetDocumentQuery, DocumentDto>
{
    public async Task<Result<DocumentDto>> HandleAsync(GetDocumentQuery query, CancellationToken cancellationToken) =>
        await Documents.FindAsync(context, query.Dataset, query.Document, cancellationToken).ConfigureAwait(false) is { } document
            ? Documents.ToDto(document)
            : Documents.NotFound;
}

internal sealed class GetDocumentContentHandler(KnowledgeDbContext context) : IQueryHandler<GetDocumentContentQuery, DocumentContent>
{
    public async Task<Result<DocumentContent>> HandleAsync(GetDocumentContentQuery query, CancellationToken cancellationToken)
    {
        var found = await (from document in context.Documents
                           join blob in context.Blobs on document.BlobId equals blob.Id
                           where document.Id == query.Document && document.DatasetId == query.Dataset
                           select new { document.Name, blob.StorageKey, blob.MediaType, blob.SizeBytes })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? Documents.NotFound : new DocumentContent(BlobKey.Parse(found.StorageKey), found.MediaType, found.Name, found.SizeBytes);
    }
}

internal sealed class ListDocumentsHandler(KnowledgeDbContext context, DocumentReadAccess access) : IQueryHandler<ListDocumentsQuery, PrismRag.Infrastructure.Api.Page<DocumentDto>>
{
    public static IReadOnlyList<string> SortFields { get; } = ["name", "createdAt", "sizeBytes"];

    public async Task<Result<PrismRag.Infrastructure.Api.Page<DocumentDto>>> HandleAsync(ListDocumentsQuery query, CancellationToken cancellationToken)
    {
        var page = query.Page;
        if (page.Sort.FirstOrDefault(field => !SortFields.Contains(field.Field, StringComparer.Ordinal)) is { } unknown)
        {
            return new ValidationError([new("sort", $"A list of documents is sorted by {string.Join(", ", SortFields)}, not '{unknown.Field}'.")]);
        }

        // The documents whose access list keeps them from the caller are left out (FR-CON-011).
        var documents = await access.FilterAsync(context.Documents.Where(document => document.DatasetId == query.Dataset), query.Dataset, cancellationToken).ConfigureAwait(false);
        if (query.Status is { Length: > 0 } status)
        {
            if (!DocumentTransitions.TryParse(status, out var wanted))
            {
                return new ValidationError([new("status", "The status is pending, queued, running, succeeded, failed or cancelled.")]);
            }

            documents = documents.Where(document => document.Status == wanted);
        }

        if (query.Search is { Length: > 0 } search)
        {
            documents = documents.Where(document => EF.Functions.ILike(document.Name, "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%"));
        }

        var offset = PrismRag.Infrastructure.Api.Cursors.Decode(page.Cursor ?? string.Empty) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(decoded.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await Order(documents, page.Sort.Count > 0 ? page.Sort : [new SortField("createdAt", Descending: true)])
            .Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PrismRag.Infrastructure.Api.Page<DocumentDto>(
            [.. rows.Take(page.Limit).Select(Documents.ToDto)],
            rows.Count > page.Limit ? PrismRag.Infrastructure.Api.Cursors.Encode("at:" + (offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            page.IncludeTotal ? await documents.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }

    private static IQueryable<Document> Order(IQueryable<Document> source, IReadOnlyList<SortField> sort)
    {
        IOrderedQueryable<Document>? ordered = null;
        foreach (var field in sort)
        {
            ordered = field.Field switch
            {
                "name" => By(ordered, field.Descending, document => document.Name),
                "sizeBytes" => By(ordered, field.Descending, document => document.SizeBytes),
                _ => By(ordered, field.Descending, document => document.CreatedAt),
            };
        }

        return ordered!.ThenBy(document => document.Id);

        IOrderedQueryable<Document> By<TKey>(IOrderedQueryable<Document>? before, bool descending, System.Linq.Expressions.Expression<Func<Document, TKey>> key) =>
            (before, descending) switch
            {
                (null, false) => source.OrderBy(key),
                (null, true) => source.OrderByDescending(key),
                (_, false) => before.ThenBy(key),
                _ => before.ThenByDescending(key),
            };
    }
}

internal sealed class UpdateDocumentHandler(KnowledgeDbContext context, TimeProvider timeProvider) : ICommandHandler<UpdateDocumentCommand, DocumentDto>
{
    public async Task<Result<DocumentDto>> HandleAsync(UpdateDocumentCommand command, CancellationToken cancellationToken)
    {
        if (await Documents.FindAsync(context, command.Dataset, command.Document, cancellationToken).ConfigureAwait(false) is not { } document)
        {
            return Documents.NotFound;
        }

        var now = timeProvider.GetUtcNow();
        if (command.Request.Name is { } name)
        {
            var renamed = document.Rename(name, now);
            if (renamed.IsFailure)
            {
                return renamed.Error;
            }
        }

        if (command.Request.Enabled is { } enabled)
        {
            document.SetEnabled(enabled, now);
        }

        if (command.Request.Overrides is { } overrides)
        {
            var problems = ParserRules.Check(overrides, "overrides").ToList();
            if (problems.Count > 0)
            {
                return new ValidationError(problems, DocumentErrorCodes.Invalid);
            }

            document.SetOverrides(overrides, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Documents.ToDto(document);
    }
}

/// <summary>
/// Removes documents (FR-ING-009): their index records, their generations, their row, and their reference to the
/// blob, which the collector removes once nothing refers to it. Their runs are cancelled by ingestion, which the
/// removal tells.
/// </summary>
internal sealed class DocumentRemover(KnowledgeDbContext context, ISearchIndexProvider search, TimeProvider timeProvider)
{
    public async Task<int> RemoveAsync(Dataset dataset, IReadOnlyList<Document> documents, CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return 0;
        }

        var collection = CollectionName.Chunks(dataset.EmbeddingDimensions);
        if (await CollectionExistsAsync(collection, cancellationToken).ConfigureAwait(false))
        {
            var index = search.GetIndex(collection);
            foreach (var document in documents)
            {
                await index.DeleteAsync(new IndexScope(dataset.WorkspaceId, dataset.Id), Filter.Eq(IndexFields.DocumentId, document.Id.ToString()), cancellationToken).ConfigureAwait(false);
            }
        }

        var now = timeProvider.GetUtcNow();
        var blobIds = documents.Select(document => document.BlobId).ToList();
        var documentIds = documents.Select(document => document.Id).ToList();
        foreach (var blob in await context.Blobs.Where(blob => blobIds.Contains(blob.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var _ in blobIds.Where(id => id == blob.Id))
            {
                blob.Release(now);
            }
        }

        context.DocumentGenerations.RemoveRange(await context.DocumentGenerations.Where(generation => documentIds.Contains(generation.DocumentId)).ToListAsync(cancellationToken).ConfigureAwait(false));
        context.Documents.RemoveRange(documents);
        dataset.RecordRemoval(documentIds, documents.Sum(document => document.SizeBytes), documents.Sum(document => document.Stats.Chunks), documents.Sum(document => document.Stats.Tokens), now);
        return documents.Count;
    }

    /// <summary>Whether the store has the collection: a dimension no record was ever written in has none.</summary>
    public async Task<bool> CollectionExistsAsync(CollectionName collection, CancellationToken cancellationToken)
    {
        try
        {
            await search.GetStatsAsync(collection, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PermanentPortException)
        {
            return false;
        }
    }
}

internal sealed class DocumentBatchHandler(KnowledgeDbContext context, DocumentRemover remover, TimeProvider timeProvider) : ICommandHandler<DocumentBatchCommand, DocumentBatchResponse>
{
    /// <summary>The most documents one batch may name.</summary>
    public const int MaximumDocuments = 500;

    public async Task<Result<DocumentBatchResponse>> HandleAsync(DocumentBatchCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (request.Action is not ("enable" or "disable" or "delete"))
        {
            return new ValidationError([new("action", "The action is enable, disable or delete.")], DocumentErrorCodes.Invalid);
        }

        if (request.DocumentIds is not { Count: > 0 and <= MaximumDocuments })
        {
            return new ValidationError([new("documentIds", $"Name one to {MaximumDocuments} documents.")], DocumentErrorCodes.Invalid);
        }

        // Ingestion moves a document's state while it runs, so a batch that lost the race reads the rows again and makes
        // its change on what is there now: the caller named no version of them, so no change of theirs is lost.
        for (var attempt = 1; ; attempt++)
        {
            context.ChangeTracker.Clear();
            if (await Datasets.FindAsync(context, command.Dataset, cancellationToken).ConfigureAwait(false) is not { } dataset)
            {
                return Datasets.NotFound;
            }

            var wanted = request.DocumentIds.Distinct().ToList();
            var documents = await context.Documents.Where(document => document.DatasetId == command.Dataset && wanted.Contains(document.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var now = timeProvider.GetUtcNow();
            if (request.Action == "delete")
            {
                await remover.RemoveAsync(dataset, documents, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                documents.ForEach(document => document.SetEnabled(request.Action == "enable", now));
            }

            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new DocumentBatchResponse(documents.Count, [.. wanted.Except(documents.Select(document => document.Id))]);
            }
            catch (DbUpdateConcurrencyException conflict)
            {
                if (attempt == MaximumAttempts)
                {
                    context.ChangeTracker.Clear();
                    return PrismRag.Infrastructure.Persistence.PersistenceErrors.From(conflict);
                }
            }
        }
    }

    private const int MaximumAttempts = 5;
}

/// <summary>Deletes the blobs nothing has referred to for the grace period, across workspaces (FR-FILE-004).</summary>
internal sealed class BlobCollector(IServiceScopeFactory scopes, SystemScope system, IBlobStore blobs, IOptions<BlobCollectorOptions> options, TimeProvider timeProvider, QuarantinePurger? quarantine = null)
{
    public async Task<int> CollectAsync(CancellationToken cancellationToken)
    {
        var before = timeProvider.GetUtcNow() - options.Value.GracePeriod;
        using var crossing = system.Begin("The blob collector removes unreferenced blobs of every workspace.");
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var unreferenced = await context.Blobs.AcrossWorkspaces().Where(blob => blob.RefCount == 0 && blob.UnreferencedSince <= before)
            .Take(options.Value.BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var blob in unreferenced)
        {
            await blobs.DeleteAsync(BlobKey.Parse(blob.StorageKey), cancellationToken).ConfigureAwait(false);
        }

        context.Blobs.RemoveRange(unreferenced);

        // Upload sessions that were neither completed nor aborted go with their parts.
        var now = timeProvider.GetUtcNow();
        var expired = await context.UploadSessions.AcrossWorkspaces().Where(session => session.ExpiresAt <= now)
            .Take(options.Value.BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var session in expired)
        {
            foreach (var part in session.Parts)
            {
                await blobs.DeleteAsync(session.PartKey(part.Number), cancellationToken).ConfigureAwait(false);
            }
        }

        context.UploadSessions.RemoveRange(expired);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Quarantined uploads go with their content once their retention has passed (FR-FILE-008).
        var purged = quarantine is null ? 0 : await quarantine.PurgeAsync(options.Value.BatchSize, cancellationToken).ConfigureAwait(false);
        return unreferenced.Count + expired.Count + purged;
    }
}

/// <summary>When the blob collector runs and what it removes, under <c>Prism:Rag:Knowledge:Blobs</c>.</summary>
internal sealed class BlobCollectorOptions
{
    public const string Section = "Prism:Rag:Knowledge:Blobs";

    /// <summary>How long a blob nothing refers to is kept, so that an upload racing its last reference does not lose it.</summary>
    public TimeSpan GracePeriod { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How often the collector runs.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The most blobs one run removes.</summary>
    public int BatchSize { get; set; } = 500;
}

/// <summary>Runs the blob collector on the scheduler role.</summary>
internal sealed partial class BlobCollectorService(IServiceProvider services, IOptions<BlobCollectorOptions> options, TimeProvider timeProvider, ILogger<BlobCollectorService> logger, HostRoleOptions? roles = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A host without roles, such as a test host, is not the scheduler.
        if (roles is null || !roles.Roles.HasFlag(HostRoles.Scheduler))
        {
            return;
        }

        // Resolved here, on the scheduler only, so that no other host needs the blob store to start.
        var collector = services.GetRequiredService<BlobCollector>();
        using var timer = new PeriodicTimer(options.Value.Interval, timeProvider);
        do
        {
            try
            {
                var collected = await collector.CollectAsync(stoppingToken).ConfigureAwait(false);
                LogCollected(logger, collected);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Removed {Count} unreferenced blobs.")]
    private static partial void LogCollected(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The blob collector failed; the next run tries again.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
