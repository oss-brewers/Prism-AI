using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Api;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Knowledge.Endpoints;

/// <summary>
/// The routes of the workspace's file manager (FR-FILE-001…007, FR-ING-001): every member lists, reads, downloads and
/// previews files; editors and above upload, import, rename, move, delete and link them, and a link also needs the
/// right to edit each dataset it adds a document to. Keys use the datasets scopes.
/// </summary>
internal sealed class FileEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var files = endpoints.MapApiGroup("files", "Files").Protected();
        files.MapGet("/", ListAsync).WithName("ListFiles").Produces<FolderContents>().RequirePermission(Permission.Read, KnowledgeEndpointModule.ReadScope);
        files.MapPost("/", UploadAsync).WithName("UploadFiles").Produces<IReadOnlyList<FileDto>>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope)
            .RequireQuota(QuotaAdmissionPoint.Upload)
            .WithStreamedBody(services => KnowledgeEndpointModule.UploadLimit(services.GetRequiredService<IOptions<UploadOptions>>().Value));
        // The actions on several files, at /api/v1/files:import, :move, :delete and :link.
        var actions = endpoints.MapGroup("/api/v1").WithTags("Files").Protected();
        actions.MapPost("/files:import", ImportAsync).WithName("ImportUrl").Produces<ImportUrlResponse>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope).RequireQuota(QuotaAdmissionPoint.Upload).Audited("file.import", "file");
        actions.MapPost("/files:move", MoveAsync).WithName("MoveFiles").Produces<ItemBatchResponse>().RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope);
        actions.MapPost("/files:delete", DeleteAsync).WithName("DeleteFiles").Produces<ItemBatchResponse>()
            .RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope).Audited("file.delete", "file");
        actions.MapPost("/files:link", LinkAsync).WithName("LinkFiles").Produces<LinkFilesResponse>().RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope);
        files.MapGet("/{fileId:guid}", GetAsync).WithName("GetFile").Produces<FileDto>().RequirePermission(Permission.Read, KnowledgeEndpointModule.ReadScope);
        files.MapPatch("/{fileId:guid}", RenameAsync).WithName("RenameFile").Produces<FileDto>().RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope);
        files.MapDelete("/{fileId:guid}", DeleteOneAsync).WithName("DeleteFile").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope).Audited("file.delete", "file", "fileId");
        files.MapGet("/{fileId:guid}/content", DownloadAsync).WithName("DownloadFile").Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .RequirePermission(Permission.Read, KnowledgeEndpointModule.ReadScope);
        files.MapGet("/{fileId:guid}/preview", PreviewAsync).WithName("PreviewFile").Produces(StatusCodes.Status200OK, contentType: "text/html")
            .RequirePermission(Permission.Read, KnowledgeEndpointModule.ReadScope);

        var folders = endpoints.MapApiGroup("folders", "Files").Protected();
        folders.MapPost("/", CreateFolderAsync).WithName("CreateFolder").Produces<FolderDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope);
        folders.MapPatch("/{folderId:guid}", RenameFolderAsync).WithName("RenameFolder").Produces<FolderDto>().RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope);
        folders.MapDelete("/{folderId:guid}", DeleteFolderAsync).WithName("DeleteFolder").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Create, KnowledgeEndpointModule.WriteScope).Audited("folder.delete", "folder", "folderId");
    }

    private static async Task<IResult> ListAsync(Guid? folderId, string? search, FileManager files, HttpContext context) =>
        (await files.ListAsync(folderId, search, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UploadAsync(Guid? folderId, FileManager files, HttpContext context)
    {
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 } boundary)
        {
            return new ValidationError([new("files", "Send the files as a multipart/form-data body.")], DocumentErrorCodes.NoFiles).ToProblem();
        }

        var result = await files.UploadAsync(folderId, ItemsOfAsync(new MultipartReader(boundary, context.Request.Body), context.RequestAborted), context.RequestAborted).ConfigureAwait(false);
        return result.Match(created => Results.Created(new Uri("/api/v1/files", UriKind.Relative), created), error => error.ToProblem());
    }

    /// <summary>
    /// Each file part as it arrives, with the folders of its name when a folder upload gives a relative path such as
    /// <c>reports/2024/q1.pdf</c>; empty, <c>.</c> and <c>..</c> segments are dropped, so that no name climbs out of the folder.
    /// </summary>
    public static async IAsyncEnumerable<UploadedItem> ItemsOfAsync(MultipartReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        while (await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false) is { } section)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                && HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value is { Length: > 0 } name
                && SegmentsOf(name) is { Count: > 0 } segments)
            {
                yield return new UploadedItem([.. segments.SkipLast(1)], new UploadedFile(segments[^1], section.Body));
            }
        }
    }

    /// <summary>The safe segments of a relative path.</summary>
    public static IReadOnlyList<string> SegmentsOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return [.. path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(segment => segment is not ("." or ".."))];
    }

    private static async Task<IResult> ImportAsync(ImportUrlRequest request, UrlImporter importer, HttpContext context) =>
        (await importer.ImportAsync(request, context.RequestAborted).ConfigureAwait(false))
            .Match(imported => Results.Created(new Uri($"/api/v1/files/{imported.File.Id}", UriKind.Relative), imported), error => error.ToProblem());

    private static async Task<IResult> MoveAsync(MoveItemsRequest request, FileManager files, HttpContext context) =>
        (await files.MoveAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAsync(DeleteItemsRequest request, FileManager files, HttpContext context) =>
        (await files.DeleteAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> LinkAsync(LinkFilesRequest request, FileManager files, HttpContext context) =>
        (await files.LinkAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetAsync(Guid fileId, FileManager files, HttpContext context) =>
        (await files.GetFileAsync(fileId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RenameAsync(Guid fileId, RenameRequest request, FileManager files, HttpContext context) =>
        (await files.RenameFileAsync(fileId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteOneAsync(Guid fileId, FileManager files, HttpContext context) =>
        (await files.DeleteAsync(new DeleteItemsRequest(FileIds: [fileId]), context.RequestAborted).ConfigureAwait(false))
            .Match(batch => batch.Affected == 1 ? Results.NoContent() : FileManager.FileNotFound.ToProblem(), error => error.ToProblem());

    private static async Task<IResult> DownloadAsync(Guid fileId, FileManager files, IBlobStore blobs, HttpContext context)
    {
        var content = await files.ContentAsync(fileId, context.RequestAborted).ConfigureAwait(false);
        if (content.IsFailure)
        {
            return content.Error.ToProblem();
        }

        var range = KnowledgeEndpointModule.SingleRange(context.Request, content.Value.Length);
        var stream = await blobs.OpenReadAsync(content.Value.Key, range, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.AcceptRanges = "bytes";
        if (range is { } part)
        {
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = $"bytes {part.Offset}-{part.End}/{content.Value.Length}";
        }

        return Results.Stream(stream, content.Value.MediaType, content.Value.FileName);
    }

    // A preview is served inline; a converted page with a policy that runs no script and loads nothing.
    private static async Task<IResult> PreviewAsync(Guid fileId, FileManager files, PreviewRenderer previews, IBlobStore blobs, HttpContext context)
    {
        var content = await files.ContentAsync(fileId, context.RequestAborted).ConfigureAwait(false);
        if (content.IsFailure)
        {
            return content.Error.ToProblem();
        }

        var preview = await previews.PreviewAsync(content.Value, context.RequestAborted).ConfigureAwait(false);
        if (preview.IsFailure)
        {
            return preview.Error.ToProblem();
        }

        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.ContentSecurityPolicy = preview.Value.Converted ? "default-src 'none'; style-src 'unsafe-inline'; sandbox" : "default-src 'none'; sandbox";
        context.Response.Headers.CacheControl = "private, max-age=300";
        var stream = await blobs.OpenReadAsync(preview.Value.Key, null, context.RequestAborted).ConfigureAwait(false);
        return Results.Stream(stream, preview.Value.MediaType);
    }

    private static async Task<IResult> CreateFolderAsync(CreateFolderRequest request, FileManager files, HttpContext context) =>
        (await files.CreateFolderAsync(request, context.RequestAborted).ConfigureAwait(false))
            .Match(folder => Results.Created(new Uri($"/api/v1/folders/{folder.Id}", UriKind.Relative), folder), error => error.ToProblem());

    private static async Task<IResult> RenameFolderAsync(Guid folderId, RenameRequest request, FileManager files, HttpContext context) =>
        (await files.RenameFolderAsync(folderId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteFolderAsync(Guid folderId, FileManager files, HttpContext context) =>
        (await files.DeleteAsync(new DeleteItemsRequest(FolderIds: [folderId]), context.RequestAborted).ConfigureAwait(false))
            .Match(batch => batch.Affected == 1 ? Results.NoContent() : FileManager.FolderNotFound.ToProblem(), error => error.ToProblem());
}
