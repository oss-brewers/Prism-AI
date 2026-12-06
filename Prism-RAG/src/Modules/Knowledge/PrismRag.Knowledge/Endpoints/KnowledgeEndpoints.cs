using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using PrismRag.Abstractions.Storage;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Knowledge.Endpoints;

/// <summary>
/// The Knowledge module's routes: datasets (FR-DS-001…009) in the workspace the request acts in. Every member lists and
/// reads the datasets they can see; editors and above create; a dataset's settings are changed by its owner, or by
/// editors and above when it is shared; it is deleted, or its sharing changed, by its owner or the workspace's owners and
/// admins. A change carries the <c>If-Match</c> of the version it was made from.
/// </summary>
internal sealed class KnowledgeEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read datasets.</summary>
    public const string ReadScope = "datasets:read";

    /// <summary>The scope a key needs to change them.</summary>
    public const string WriteScope = "datasets:write";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var datasets = endpoints.MapApiGroup("datasets", "Knowledge").Protected();
        datasets.MapGet("/", ListAsync).WithName("ListDatasets").Produces<Page<DatasetDto>>().RequirePermission(Permission.Read, ReadScope);
        datasets.MapPost("/", CreateAsync).WithName("CreateDataset").Produces<DatasetDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, WriteScope);
        datasets.MapGet("/{datasetId}", GetAsync).WithName("GetDataset").Produces<DatasetDto>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        // The permission comes before the entity tag, so that a caller who may not see the dataset learns nothing of it.
        datasets.MapPatch("/{datasetId}", UpdateAsync).WithName("UpdateDataset").Produces<DatasetDto>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).RequireIfMatch().Audited("dataset.update", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapDelete("/{datasetId}", DeleteAsync).WithName("DeleteDataset").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, WriteScope, DatasetRefResolver.Kind).Audited("dataset.delete", "dataset", DatasetRefResolver.RouteValue);
        // Tag sets (FR-DS-010): a tag source designated; its tags listed, renamed, merged and deleted across the datasets that use it.
        datasets.MapPut("/{datasetId}/tag-source", async (string datasetId, TagSourceRequest request, TagSetService tags, HttpContext context) =>
                (await tags.DesignateAsync(DatasetId.Parse(datasetId), request.Enabled, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SetTagSource").Produces<DatasetDto>().RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("dataset.tag_source", DatasetRefResolver.Kind, DatasetRefResolver.RouteValue);
        datasets.MapGet("/{datasetId}/tags", async (string datasetId, TagSetService tags, HttpContext context) =>
                (await tags.ListAsync(DatasetId.Parse(datasetId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListTags").Produces<IReadOnlyList<TagCountDto>>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapPost("/{datasetId}/tags:rename", async (string datasetId, RenameTagRequest request, TagSetService tags, HttpContext context) =>
                (await tags.RenameAsync(DatasetId.Parse(datasetId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("RenameTag").Produces<TagChangeResponse>().RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("dataset.tag_rename", DatasetRefResolver.Kind, DatasetRefResolver.RouteValue);
        datasets.MapPost("/{datasetId}/tags:merge", async (string datasetId, MergeTagsRequest request, TagSetService tags, HttpContext context) =>
                (await tags.MergeAsync(DatasetId.Parse(datasetId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("MergeTags").Produces<TagChangeResponse>().RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("dataset.tag_merge", DatasetRefResolver.Kind, DatasetRefResolver.RouteValue);
        datasets.MapDelete("/{datasetId}/tags/{tag}", async (string datasetId, string tag, TagSetService tags, HttpContext context) =>
                (await tags.DeleteAsync(DatasetId.Parse(datasetId), tag, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("DeleteTag").Produces<TagChangeResponse>().RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("dataset.tag_delete", DatasetRefResolver.Kind, DatasetRefResolver.RouteValue);
        datasets.MapGet("/{datasetId}/stats", StatsAsync).WithName("GetDatasetStats").Produces<DatasetStats>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);

        // A dataset's documents (FR-ING-001, 007, 009): adding, changing and removing them is editing the dataset.
        datasets.MapGet("/{datasetId}/documents", ListDocumentsAsync).WithName("ListDocuments").Produces<Page<DocumentDto>>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapPost("/{datasetId}/documents", UploadAsync).WithName("UploadDocuments").Produces<IReadOnlyList<DocumentDto>>(StatusCodes.Status201Created)
            // The body is read as it arrives, so no content type is declared: a route that refused others before its
            // permission filter would tell a caller who may not see the dataset that it exists.
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind)
            .WithStreamedBody(services => UploadLimit(services.GetRequiredService<IOptions<UploadOptions>>().Value));
        datasets.MapPost("/{datasetId}/documents:batch", BatchAsync).WithName("BatchDocuments").Produces<DocumentBatchResponse>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/documents/{documentId}", GetDocumentAsync).WithName("GetDocument").Produces<DocumentDto>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/documents/{documentId}/chunks", ListChunksAsync).WithName("ListChunks").Produces<Page<ChunkView>>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapPatch("/{datasetId}/documents/{documentId}", UpdateDocumentAsync).WithName("UpdateDocument").Produces<DocumentDto>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);

        // A document's chunks by hand (FR-CHK-003…007): changing them is editing the dataset, reading them is reading it.
        datasets.MapPost("/{datasetId}/documents/{documentId}/chunks", AddChunkAsync).WithName("AddChunk").Produces<ChunkView>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("chunk.add", "document", "documentId");
        datasets.MapPost("/{datasetId}/documents/{documentId}/chunks:batch", BatchChunksAsync).WithName("BatchChunks").Produces<ChunkBatchResponse>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("chunk.batch", "document", "documentId");
        datasets.MapPatch("/{datasetId}/documents/{documentId}/chunks/{chunkId}", UpdateChunkAsync).WithName("UpdateChunk").Produces<ChunkView>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("chunk.update", "chunk", "chunkId");
        datasets.MapDelete("/{datasetId}/documents/{documentId}/chunks/{chunkId}", DeleteChunkAsync).WithName("DeleteChunk").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("chunk.delete", "chunk", "chunkId");
        datasets.MapGet("/{datasetId}/edits", DatasetEditsAsync).WithName("GetDatasetManualEdits").Produces<ManualEditSummary>()
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/documents/{documentId}/edits", EditsAsync).WithName("GetManualEdits").Produces<ManualEditSummary>()
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/documents/{documentId}/parsed", ParsedAsync).WithName("GetParsedDocument").Produces<ParsedDocumentView>()
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);

        // A dataset's metadata (FR-DS-011, 012) and the check of another embedding model (FR-DS-003).
        datasets.MapGet("/{datasetId}/metadata", MetadataAsync).WithName("GetMetadata").Produces<MetadataSummary>()
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapPatch("/{datasetId}/metadata", UpdateMetadataAsync).WithName("UpdateMetadata").Produces<MetadataUpdateResponse>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("metadata.update", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapPost("/{datasetId}/metadata/fields", AddMetadataFieldAsync).WithName("AddMetadataField").Produces<MetadataFieldSummary>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("metadata.field_add", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapPatch("/{datasetId}/metadata/fields/{name}", UpdateMetadataFieldAsync).WithName("UpdateMetadataField").Produces<MetadataSummary>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("metadata.field_update", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapDelete("/{datasetId}/metadata/fields/{name}", DeleteMetadataFieldAsync).WithName("DeleteMetadataField").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("metadata.field_delete", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapPost("/{datasetId}/embedding-model:check", CheckEmbeddingModelAsync).WithName("CheckEmbeddingModel").Produces<EmbeddingCompatibility>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        datasets.MapDelete("/{datasetId}/documents/{documentId}", DeleteDocumentAsync).WithName("DeleteDocument").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).Audited("document.delete", "document", "documentId");
        // Resumable uploads (design document 07, section 1.5): a session, its parts, then completion or abort.
        datasets.MapPost("/{datasetId}/uploads", CreateUploadAsync).WithName("CreateUpload").Produces<UploadSessionDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/uploads/{uploadId:guid}", GetUploadAsync).WithName("GetUpload").Produces<UploadSessionDto>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        datasets.MapPut("/{datasetId}/uploads/{uploadId:guid}/parts/{number:int}", PutPartAsync).WithName("PutUploadPart").Produces<UploadSessionDto>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).WithStreamedBody(_ => ResumableUploadService.MaxPartBytes);
        datasets.MapPost("/{datasetId}/uploads/{uploadId:guid}/complete", CompleteUploadAsync).WithName("CompleteUpload").Produces<DocumentDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        datasets.MapDelete("/{datasetId}/uploads/{uploadId:guid}", AbortUploadAsync).WithName("AbortUpload").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind);
        // The images of a document's chunks and its thumbnail (FR-PARSE-031, 032), with cache headers; an embed token reads the
        // images of the documents of the resource it opens, and nothing else.
        datasets.MapGet("/{datasetId}/documents/{documentId}/images/{imageId}", ImageAsync).WithName("GetDocumentImage").Produces(StatusCodes.Status200OK, contentType: "image/png")
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        datasets.MapGet("/{datasetId}/documents/{documentId}/thumbnail", ThumbnailAsync).WithName("GetDocumentThumbnail").Produces(StatusCodes.Status200OK, contentType: "image/png")
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        // A document by its id alone (FR-ID-022): what members may do follows its dataset, and its uploader keeps read,
        // update and delete on it after losing access to the dataset or the workspace, and on nothing else.
        var documents = endpoints.MapApiGroup("documents", "Knowledge").Protected();
        documents.MapGet("/{documentId}", GetDocumentByIdAsync).WithName("GetDocumentById").Produces<DocumentDto>()
            .RequirePermission(Permission.Read, ReadScope, DocumentRefResolver.Kind);
        documents.MapPatch("/{documentId}", UpdateDocumentByIdAsync).WithName("UpdateDocumentById").Produces<DocumentDto>()
            .RequirePermission(Permission.Edit, WriteScope, DocumentRefResolver.Kind);
        documents.MapDelete("/{documentId}", DeleteDocumentByIdAsync).WithName("DeleteDocumentById").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, DocumentRefResolver.Kind).Audited("document.delete", "document", DocumentRefResolver.RouteValue);
        var catalog = endpoints.MapApiGroup("catalog", "Knowledge").Protected();
        catalog.MapGet("/parsers", ParsersAsync).WithName("ListParsers").Produces<IReadOnlyList<ParserCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        catalog.MapGet("/templates", () => Results.Ok(Domain.ParsingModeDefaults.Catalog)).WithName("ListTemplates").Produces<IReadOnlyList<TemplateCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        var embedded = endpoints.MapApiGroup("public", "Knowledge").Protected();
        embedded.MapGet("/documents/{documentId}/images/{imageId}", EmbeddedImageAsync).WithName("GetEmbeddedDocumentImage").Produces(StatusCodes.Status200OK, contentType: "image/png")
            .AllowAnonymousBecause("An embed token opens it; the handler serves only the images of the datasets of the resource the token opens.");
        datasets.MapGet("/{datasetId}/documents/{documentId}/content", DownloadAsync).WithName("DownloadDocument").Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
    }

    /// <summary>The largest upload body: the files a request may hold at their largest, with room for the parts' headers.</summary>
    public static long UploadLimit(UploadOptions options) => (options.MaxFileBytes * options.MaxFilesPerRequest) + (64L * 1024 * options.MaxFilesPerRequest);

    private static DocumentId Document(string documentId) => DocumentId.TryParse(documentId, out var id) ? id : default;

    // The chunks of a document's active generation in reading order (FR-CHK-001): the cursor is the place of the next page's first chunk.
    private static async Task<IResult> ListChunksAsync(string datasetId, string documentId, PageRequest page, string? search, bool? available, IChunkStore chunks, HttpContext context)
    {
        var offset = page.Cursor is { } cursor && int.TryParse(Cursors.Decode(cursor), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var start) ? start : 0;
        var found = await chunks.ListAsync(Dataset(datasetId), Document(documentId), search, available, offset, page.Limit, context.RequestAborted).ConfigureAwait(false);
        return found is null
            ? Documents.NotFound.ToProblem()
            : Results.Ok(new Page<ChunkView>(found, found.Count == page.Limit ? Cursors.Encode((offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null, null));
    }

    private static async Task<IResult> AddChunkAsync(string datasetId, string documentId, AddChunkRequest request, ChunkEditor editor, HttpContext context) =>
        (await editor.AddAsync(Dataset(datasetId), Document(documentId), request, context.RequestAborted).ConfigureAwait(false))
            .Match(chunk => Results.Created(new Uri($"/api/v1/datasets/{datasetId}/documents/{documentId}/chunks/{chunk.Id}", UriKind.Relative), chunk), error => error.ToProblem());

    private static async Task<IResult> BatchChunksAsync(string datasetId, string documentId, ChunkBatchRequest request, ChunkEditor editor, HttpContext context) =>
        (await editor.BatchAsync(Dataset(datasetId), Document(documentId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateChunkAsync(string datasetId, string documentId, string chunkId, UpdateChunkRequest request, ChunkEditor editor, HttpContext context) =>
        (await editor.UpdateAsync(Dataset(datasetId), Document(documentId), chunkId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteChunkAsync(string datasetId, string documentId, string chunkId, ChunkEditor editor, HttpContext context) =>
        (await editor.BatchAsync(Dataset(datasetId), Document(documentId), new ChunkBatchRequest("delete", [chunkId]), context.RequestAborted).ConfigureAwait(false))
            .Match(batch => batch.Affected == 1 ? Results.NoContent() : Error.NotFound(ChunkErrorCodes.NotFound, $"The document has no chunk {chunkId}.").ToProblem(), error => error.ToProblem());

    private static async Task<IResult> EditsAsync(string datasetId, string documentId, ChunkEditor editor, HttpContext context) =>
        (await editor.EditsAsync(Dataset(datasetId), Document(documentId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DatasetEditsAsync(string datasetId, ChunkEditor editor, HttpContext context) =>
        (await editor.DatasetEditsAsync(Dataset(datasetId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ParsedAsync(string datasetId, string documentId, ChunkEditor editor, HttpContext context) =>
        (await editor.ParsedAsync(Dataset(datasetId), Document(documentId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> MetadataAsync(string datasetId, MetadataCatalog catalog, HttpContext context) =>
        (await catalog.SummaryAsync(Dataset(datasetId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateMetadataAsync(string datasetId, MetadataUpdateRequest request, MetadataCatalog catalog, HttpContext context) =>
        (await catalog.UpdateAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> AddMetadataFieldAsync(string datasetId, MetadataFieldDefinition request, MetadataCatalog catalog, HttpContext context) =>
        (await catalog.AddFieldAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false))
            .Match(field => Results.Created(new Uri($"/api/v1/datasets/{datasetId}/metadata/fields/{field.Name}", UriKind.Relative), field), error => error.ToProblem());

    private static async Task<IResult> UpdateMetadataFieldAsync(string datasetId, string name, MetadataFieldUpdate request, MetadataCatalog catalog, HttpContext context) =>
        (await catalog.UpdateFieldAsync(Dataset(datasetId), name, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteMetadataFieldAsync(string datasetId, string name, MetadataCatalog catalog, HttpContext context) =>
        (await catalog.DeleteFieldAsync(Dataset(datasetId), name, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CheckEmbeddingModelAsync(string datasetId, EmbeddingModelCheckRequest request, EmbeddingCompatibilityChecker checker, HttpContext context) =>
        (await checker.CheckAsync(Dataset(datasetId), request.Model, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListDocumentsAsync(string datasetId, PageRequest page, string? search, string? status, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListDocumentsQuery(Dataset(datasetId), search, status, page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UploadAsync(string datasetId, bool? autoParse, DocumentUploader uploader, HttpContext context)
    {
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 } boundary)
        {
            return new ValidationError([new("files", "Send the files as a multipart/form-data body.")], DocumentErrorCodes.NoFiles).ToProblem();
        }

        var result = await uploader.UploadAsync(Dataset(datasetId), FilesOfAsync(new MultipartReader(boundary, context.Request.Body), context.RequestAborted), autoParse ?? false, expectedSha256: null, context.RequestAborted).ConfigureAwait(false);
        return result.Match(documents => Results.Created(new Uri($"/api/v1/datasets/{datasetId}/documents", UriKind.Relative), documents), error => error.ToProblem());
    }

    // Each file part as it arrives, read once and in order; the other parts are skipped.
    private static async IAsyncEnumerable<UploadedFile> FilesOfAsync(MultipartReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false) is { } section)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                && HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value is { Length: > 0 } name)
            {
                yield return new UploadedFile(Path.GetFileName(name), section.Body);
            }
        }
    }

    private static async Task<IResult> BatchAsync(string datasetId, DocumentBatchRequest request, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.SendAsync(new DocumentBatchCommand(Dataset(datasetId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetDocumentAsync(string datasetId, string documentId, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetDocumentQuery(Dataset(datasetId), Document(documentId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateDocumentAsync(string datasetId, string documentId, UpdateDocumentRequest request, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.SendAsync(new UpdateDocumentCommand(Dataset(datasetId), Document(documentId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteDocumentAsync(string datasetId, string documentId, IDispatcher dispatcher, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DocumentBatchCommand(Dataset(datasetId), new DocumentBatchRequest("delete", [Document(documentId)])), context.RequestAborted).ConfigureAwait(false);
        return result.Match(batch => batch.Affected == 1 ? Results.NoContent() : Documents.NotFound.ToProblem(), error => error.ToProblem());
    }

    private static Task<IResult> GetDocumentByIdAsync(string documentId, IDispatcher dispatcher, SystemScope system, HttpContext context) =>
        InDocumentWorkspaceAsync(context, system, async dataset =>
            (await dispatcher.QueryAsync(new GetDocumentQuery(dataset, Document(documentId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult());

    private static Task<IResult> UpdateDocumentByIdAsync(string documentId, UpdateDocumentRequest request, IDispatcher dispatcher, SystemScope system, HttpContext context) =>
        InDocumentWorkspaceAsync(context, system, async dataset =>
            (await dispatcher.SendAsync(new UpdateDocumentCommand(dataset, Document(documentId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult());

    private static Task<IResult> DeleteDocumentByIdAsync(string documentId, IDispatcher dispatcher, SystemScope system, HttpContext context) =>
        InDocumentWorkspaceAsync(context, system, async dataset =>
        {
            var result = await dispatcher.SendAsync(new DocumentBatchCommand(dataset, new DocumentBatchRequest("delete", [Document(documentId)])), context.RequestAborted).ConfigureAwait(false);
            return result.Match(batch => batch.Affected == 1 ? Results.NoContent() : Documents.NotFound.ToProblem(), error => error.ToProblem());
        });

    // The work of a route of a document by its id runs in the document's own workspace, which the caller's request may
    // not be in: the uploader's personal one, for an uploader who left. The permission filter has decided already.
    private static async Task<IResult> InDocumentWorkspaceAsync(HttpContext context, SystemScope system, Func<DatasetId, Task<IResult>> work)
    {
        if (context.Items[DocumentRefResolver.DatasetItem] is not (WorkspaceId workspace, DatasetId dataset))
        {
            return Documents.NotFound.ToProblem();
        }

        UserId? user = UserId.TryParse(context.User.FindFirst(PrismRagClaimTypes.UserId)?.Value, out var caller) ? caller : null;
        using (system.Begin("Acting on a document by its id in its own workspace (FR-ID-022)"))
        using (WorkspaceScope.Begin(workspace, user))
        {
            return await work(dataset).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> CreateUploadAsync(string datasetId, CreateUploadRequest request, ResumableUploadService uploads, HttpContext context) =>
        (await uploads.CreateAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false))
            .Match(session => Results.Created(new Uri($"/api/v1/datasets/{datasetId}/uploads/{session.Id}", UriKind.Relative), session), error => error.ToProblem());

    private static async Task<IResult> GetUploadAsync(string datasetId, Guid uploadId, ResumableUploadService uploads, HttpContext context) =>
        (await uploads.GetAsync(Dataset(datasetId), uploadId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> PutPartAsync(string datasetId, Guid uploadId, int number, ResumableUploadService uploads, HttpContext context) =>
        (await uploads.PutPartAsync(Dataset(datasetId), uploadId, number, context.Request.Body, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CompleteUploadAsync(string datasetId, Guid uploadId, CompleteUploadRequest request, ResumableUploadService uploads, HttpContext context) =>
        (await uploads.CompleteAsync(Dataset(datasetId), uploadId, request, context.RequestAborted).ConfigureAwait(false))
            .Match(document => Results.Created(new Uri($"/api/v1/datasets/{datasetId}/documents/{document.Id}", UriKind.Relative), document), error => error.ToProblem());

    private static async Task<IResult> AbortUploadAsync(string datasetId, Guid uploadId, ResumableUploadService uploads, HttpContext context) =>
        (await uploads.AbortAsync(Dataset(datasetId), uploadId, context.RequestAborted).ConfigureAwait(false)).Match(_ => Results.NoContent(), error => error.ToProblem());

    // The original, as stored, offered as an attachment and never sniffed by the browser; ranges are served (FR-ING-009).
    private static async Task<IResult> DownloadAsync(string datasetId, string documentId, IDispatcher dispatcher, IBlobStore blobs, HttpContext context)
    {
        var content = await dispatcher.QueryAsync(new GetDocumentContentQuery(Dataset(datasetId), Document(documentId)), context.RequestAborted).ConfigureAwait(false);
        if (content.IsFailure)
        {
            return content.Error.ToProblem();
        }

        // One range of bytes is read from the store itself, so that a part of a large file is served without the rest.
        var length = content.Value.Length;
        var range = SingleRange(context.Request, length);
        var stream = await blobs.OpenReadAsync(content.Value.Key, range, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.AcceptRanges = "bytes";
        if (range is { } part)
        {
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = $"bytes {part.Offset}-{part.End}/{length}";
        }

        return Results.Stream(stream, content.Value.MediaType, content.Value.FileName);
    }

    private static async Task<IResult> ParsersAsync(IDispatcher dispatcher, HttpContext context)
    {
        var parsers = await dispatcher.QueryAsync(new ListParsersQuery(), context.RequestAborted).ConfigureAwait(false);
        return parsers.IsFailure ? parsers.Error.ToProblem() : Results.Ok(parsers.Value);
    }

    private static async Task<IResult> ImageAsync(string datasetId, string documentId, string imageId, IDispatcher dispatcher, IBlobStore blobs, HttpContext context)
    {
        var image = await dispatcher.QueryAsync(new GetDocumentImageQuery(Dataset(datasetId), Document(documentId), imageId), context.RequestAborted).ConfigureAwait(false);
        return image.IsFailure ? image.Error.ToProblem() : await StreamImageAsync(image.Value, blobs, context).ConfigureAwait(false);
    }

    private static async Task<IResult> EmbeddedImageAsync(string documentId, string imageId, IDispatcher dispatcher, IBlobStore blobs, IEnumerable<IEmbedResourceDatasets> resources, HttpContext context)
    {
        // Only an embed token reads here, and only the images of the documents its resource answers from.
        if (EmbedGrant.Of(context.User) is not { } grant || !DocumentId.TryParse(documentId, out var document))
        {
            return Documents.NotFound.ToProblem();
        }

        var datasets = new List<DatasetId>();
        foreach (var resource in resources.Where(resource => string.Equals(resource.ResourceKind, grant.ResourceKind, StringComparison.Ordinal)))
        {
            datasets.AddRange(await resource.DatasetsAsync(grant.ResourceId, context.RequestAborted).ConfigureAwait(false));
        }

        if (datasets.Count == 0)
        {
            return Documents.NotFound.ToProblem();
        }

        var image = await dispatcher.QueryAsync(new GetDocumentImageQuery(null, document, imageId, datasets), context.RequestAborted).ConfigureAwait(false);
        return image.IsFailure ? image.Error.ToProblem() : await StreamImageAsync(image.Value, blobs, context).ConfigureAwait(false);
    }

    private static async Task<IResult> ThumbnailAsync(string datasetId, string documentId, IDispatcher dispatcher, IBlobStore blobs, HttpContext context)
    {
        var thumbnail = await dispatcher.QueryAsync(new GetDocumentThumbnailQuery(Dataset(datasetId), Document(documentId)), context.RequestAborted).ConfigureAwait(false);
        if (thumbnail.IsFailure)
        {
            return thumbnail.Error.ToProblem();
        }

        if (thumbnail.Value.Key is { } key)
        {
            return await StreamImageAsync(new DocumentImageContent(key, "image/png", '"' + Path.GetFileNameWithoutExtension(key.ToString()) + '"'), blobs, context).ConfigureAwait(false);
        }

        // No thumbnail yet, or none for the format: a placeholder naming the file's type, which a later request may replace.
        context.Response.Headers.CacheControl = "private, no-cache";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Text(ThumbnailPlaceholder.Svg(thumbnail.Value.FileName), "image/svg+xml");
    }

    // An image's blob is named by its content, so it never changes: it may be kept, and a request that has it is answered 304.
    private static async Task<IResult> StreamImageAsync(DocumentImageContent image, IBlobStore blobs, HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, max-age=86400, immutable";
        context.Response.Headers.ETag = image.ETag;
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (context.Request.Headers.IfNoneMatch.Contains(image.ETag))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        var stream = await blobs.OpenReadAsync(image.Key, null, context.RequestAborted).ConfigureAwait(false);
        return Results.Stream(stream, image.MediaType);
    }

    // The one satisfiable range a request asks for, or null for the whole file; several ranges are served as the whole.
    internal static ByteRange? SingleRange(HttpRequest request, long length)
    {
        if (!RangeHeaderValue.TryParse(request.Headers.Range.ToString(), out var header) || header.Ranges.Count != 1 || length == 0)
        {
            return null;
        }

        var item = header.Ranges.First();
        var from = item.From ?? Math.Max(0, length - item.To.GetValueOrDefault());
        var to = item.From is null ? length - 1 : Math.Min(item.To ?? length - 1, length - 1);
        return from <= to && from < length ? new ByteRange(from, to - from + 1) : null;
    }

    // The permission filter has resolved the workspace, and the dataset where the route names one, before a handler runs.
    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static DatasetId Dataset(string datasetId) => DatasetId.Parse(datasetId);

    private static IResult Versioned(Result<VersionedDataset> result, HttpContext context, int status = StatusCodes.Status200OK)
    {
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        EntityTags.Set(context.Response, result.Value.Version);
        return status == StatusCodes.Status201Created
            ? Results.Created(new Uri($"/api/v1/datasets/{result.Value.Dataset.Id}", UriKind.Relative), result.Value.Dataset)
            : Results.Ok(result.Value.Dataset);
    }

    private static async Task<IResult> ListAsync(PageRequest page, string? search, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListDatasetsQuery(Workspace(workspace), search, page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(CreateDatasetRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new CreateDatasetCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false), context, StatusCodes.Status201Created);

    private static async Task<IResult> GetAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.QueryAsync(new GetDatasetQuery(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> UpdateAsync(string datasetId, UpdateDatasetRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        // The If-Match filter has checked that the header names a tag.
        var ifMatch = EntityTags.IfMatch(context.Request).GetValueOrDefault();
        return Versioned(await dispatcher.SendAsync(new UpdateDatasetCommand(Workspace(workspace), Dataset(datasetId), request, ifMatch), context.RequestAborted).ConfigureAwait(false), context);
    }

    private static async Task<IResult> DeleteAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteDatasetCommand(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> StatsAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetDatasetStatsQuery(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
