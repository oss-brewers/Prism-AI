using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>A file to keep, with the folders above it as a folder upload gives them (FR-FILE-001).</summary>
/// <param name="Folders">The names of the folders from the target folder down, which are made where missing.</param>
/// <param name="File">The file's name and content.</param>
internal sealed record UploadedItem(IReadOnlyList<string> Folders, UploadedFile File);

/// <summary>Where a file's content is, to download or preview it.</summary>
internal sealed record FileContent(BlobKey Key, string MediaType, string FileName, long Length, string Sha256, WorkspaceId Workspace);

/// <summary>
/// The workspace's file manager (FR-FILE-001…006): folders made, renamed, moved and deleted with everything in them;
/// files uploaded (a folder upload keeps its tree), renamed, moved, downloaded and deleted with their documents; files
/// linked to datasets, each link a document sharing the file's blob; and items found by name. A blob goes only when no
/// file or document refers to it any more, which the collector sees to.
/// </summary>
internal sealed class FileManager(
    KnowledgeDbContext context,
    ContentStore store,
    IBlobStore blobs,
    DocumentRemover remover,
    IKnowledgeAuthorizer permissions,
    IKnowledgeContext workspace,
    IOptions<UploadOptions> options,
    TimeProvider timeProvider)
{
    /// <summary>The most items one batch may name.</summary>
    public const int MaximumItems = 500;

    /// <summary>The most items a search answers.</summary>
    public const int MaximumResults = 200;

    public static Error FileNotFound { get; } = Error.NotFound(FileErrorCodes.NotFound, "There is no file with this id in the workspace.");

    public static Error FolderNotFound { get; } = Error.NotFound(FileErrorCodes.FolderNotFound, "There is no folder with this id in the workspace.");

    private WorkspaceId Workspace => workspace.Current ?? throw new InvalidOperationException("The file manager acts in a workspace.");

    /// <summary>A folder's folders and files with the breadcrumbs down to it; or, with a search, the items whose names hold it, anywhere.</summary>
    public async Task<Result<FolderContents>> ListAsync(Guid? folderId, string? search, CancellationToken cancellationToken)
    {
        if (search is { Length: > 0 } text)
        {
            var pattern = "%" + text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            var foundFolders = await context.Folders.AsNoTracking().Where(folder => EF.Functions.ILike(folder.Name, pattern)).OrderBy(folder => folder.NameKey).Take(MaximumResults).ToListAsync(cancellationToken).ConfigureAwait(false);
            var foundFiles = await context.Files.AsNoTracking().Where(file => EF.Functions.ILike(file.Name, pattern)).OrderBy(file => file.NameKey).Take(MaximumResults).ToListAsync(cancellationToken).ConfigureAwait(false);
            return new FolderContents(null, [], [.. foundFolders.Select(folder => folder.ToDto())], await DtosAsync(foundFiles, cancellationToken).ConfigureAwait(false));
        }

        Folder? current = null;
        if (folderId is { } id && (current = await context.Folders.AsNoTracking().FirstOrDefaultAsync(folder => folder.Id == id, cancellationToken).ConfigureAwait(false)) is null)
        {
            return FolderNotFound;
        }

        var folders = await context.Folders.AsNoTracking().Where(folder => folder.ParentId == folderId).OrderBy(folder => folder.NameKey).ToListAsync(cancellationToken).ConfigureAwait(false);
        var files = await context.Files.AsNoTracking().Where(file => file.FolderId == folderId).OrderBy(file => file.NameKey).ToListAsync(cancellationToken).ConfigureAwait(false);
        var trail = current is null ? [] : await BreadcrumbsAsync(current, cancellationToken).ConfigureAwait(false);
        return new FolderContents(current?.ToDto(), trail, [.. folders.Select(folder => folder.ToDto())], await DtosAsync(files, cancellationToken).ConfigureAwait(false));
    }

    public async Task<Result<FolderDto>> CreateFolderAsync(CreateFolderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Folder? parent = null;
        if (request.ParentId is { } parentId && (parent = await context.Folders.FirstOrDefaultAsync(folder => folder.Id == parentId, cancellationToken).ConfigureAwait(false)) is null)
        {
            return FolderNotFound;
        }

        var created = Folder.Create(new IdFactory(timeProvider).NewGuid(), Workspace, parent, request.Name, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        if (await NameTakenAsync(request.ParentId, created.Value.NameKey, null, cancellationToken).ConfigureAwait(false))
        {
            return NameTaken(created.Value.Name);
        }

        context.Folders.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return created.Value.ToDto();
    }

    public async Task<Result<FolderDto>> RenameFolderAsync(Guid id, RenameRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Folders.FirstOrDefaultAsync(folder => folder.Id == id, cancellationToken).ConfigureAwait(false) is not { } folder)
        {
            return FolderNotFound;
        }

        var renamed = folder.Rename(request.Name, timeProvider.GetUtcNow());
        if (renamed.IsFailure)
        {
            return renamed.Error;
        }

        if (await NameTakenAsync(folder.ParentId, folder.NameKey, folder.Id, cancellationToken).ConfigureAwait(false))
        {
            return NameTaken(folder.Name);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return folder.ToDto();
    }

    public async Task<Result<FileDto>> GetFileAsync(Guid id, CancellationToken cancellationToken) =>
        await context.Files.AsNoTracking().FirstOrDefaultAsync(file => file.Id == id, cancellationToken).ConfigureAwait(false) is { } file
            ? (await DtosAsync([file], cancellationToken).ConfigureAwait(false))[0]
            : FileNotFound;

    public async Task<Result<FileDto>> RenameFileAsync(Guid id, RenameRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Files.FirstOrDefaultAsync(file => file.Id == id, cancellationToken).ConfigureAwait(false) is not { } file)
        {
            return FileNotFound;
        }

        var renamed = file.Rename(request.Name, timeProvider.GetUtcNow());
        if (renamed.IsFailure)
        {
            return renamed.Error;
        }

        if (await NameTakenAsync(file.FolderId, file.NameKey, file.Id, cancellationToken).ConfigureAwait(false))
        {
            return NameTaken(file.Name);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (await DtosAsync([file], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Keeps uploaded files in a folder, making the folders a folder upload names; a name taken in its folder gets a number.</summary>
    public async Task<Result<IReadOnlyList<FileDto>>> UploadAsync(Guid? folderId, IAsyncEnumerable<UploadedItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        Folder? target = null;
        if (folderId is { } id && (target = await context.Folders.FirstOrDefaultAsync(folder => folder.Id == id, cancellationToken).ConfigureAwait(false)) is null)
        {
            return FolderNotFound;
        }

        var limits = options.Value;
        var ids = new IdFactory(timeProvider);
        var written = new List<BlobKey>();
        var created = new List<StoredFile>();
        try
        {
            await foreach (var item in items.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (created.Count == limits.MaxFilesPerRequest)
                {
                    return new ValidationError([new("files", $"Upload at most {limits.MaxFilesPerRequest} files at a time.")], DocumentErrorCodes.TooManyFiles);
                }

                var folder = target;
                foreach (var name in item.Folders)
                {
                    var made = await FolderOfAsync(folder, name, ids, cancellationToken).ConfigureAwait(false);
                    if (made.IsFailure)
                    {
                        return made.Error;
                    }

                    folder = made.Value;
                }

                var stored = await store.StoreAsync(Workspace, item.File, limits, ids, written, null, "file", cancellationToken).ConfigureAwait(false);
                if (stored.IsFailure)
                {
                    return stored.Error;
                }

                var file = StoredFile.Create(ids.NewGuid(), Workspace, folder?.Id, stored.Value, await FreeNameAsync(folder?.Id, item.File.FileName, created, cancellationToken).ConfigureAwait(false), "upload", null, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow());
                if (file.IsFailure)
                {
                    return file.Error;
                }

                context.Files.Add(file.Value);
                created.Add(file.Value);
            }

            if (created.Count == 0)
            {
                return new ValidationError([new("files", "Send at least one file, as a part of a multipart/form-data body.")], DocumentErrorCodes.NoFiles);
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            written.Clear();
            return await DtosAsync(created, cancellationToken).ConfigureAwait(false);
        }
        catch (BadHttpRequestException failure) when (failure.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, failure.Message);
        }
        catch (IOException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ValidationError([new("files", "The multipart body is malformed or ended before its files did.")], DocumentErrorCodes.NoFiles);
        }
        finally
        {
            foreach (var key in written)
            {
                await blobs.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Keeps one stored blob as a file, as an import does; the blob's reference is the file's.</summary>
    public async Task<Result<StoredFile>> KeepAsync(Guid? folderId, Blob blob, string name, string source, string? sourceUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var file = StoredFile.Create(new IdFactory(timeProvider).NewGuid(), Workspace, folderId, blob, await FreeNameAsync(folderId, name, [], cancellationToken).ConfigureAwait(false), source, sourceUrl, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow());
        if (file.IsFailure)
        {
            return file.Error;
        }

        context.Files.Add(file.Value);
        return file.Value;
    }

    /// <summary>Moves files and folders into a folder (FR-FILE-005); a folder cannot move into itself or within itself, nor onto a taken name.</summary>
    public async Task<Result<ItemBatchResponse>> MoveAsync(MoveItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (fileIds, folderIds) = (request.FileIds ?? [], request.FolderIds ?? []);
        if (fileIds.Count + folderIds.Count is 0 or > MaximumItems)
        {
            return new ValidationError([new("fileIds", $"Name one to {MaximumItems} files and folders.")], FileErrorCodes.Invalid);
        }

        Folder? target = null;
        if (request.TargetFolderId is { } targetId && (target = await context.Folders.FirstOrDefaultAsync(folder => folder.Id == targetId, cancellationToken).ConfigureAwait(false)) is null)
        {
            return FolderNotFound;
        }

        var now = timeProvider.GetUtcNow();
        var failures = new List<ItemFailure>();
        var affected = 0;
        foreach (var id in folderIds.Distinct())
        {
            var folder = await context.Folders.FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
            if (folder is null)
            {
                failures.Add(new ItemFailure(id, FileErrorCodes.FolderNotFound, "There is no folder with this id in the workspace."));
                continue;
            }

            if (target is not null && folder.Contains(target))
            {
                failures.Add(new ItemFailure(id, FileErrorCodes.MoveIntoDescendant, $"{folder.Name} cannot move into itself or a folder within it."));
                continue;
            }

            if (await NameTakenAsync(target?.Id, folder.NameKey, folder.Id, cancellationToken).ConfigureAwait(false))
            {
                failures.Add(new ItemFailure(id, FileErrorCodes.NameTaken, $"The folder has an item named {folder.Name} already."));
                continue;
            }

            var oldPrefix = folder.Path;
            folder.MoveTo(target, now);
            foreach (var within in await context.Folders.Where(candidate => candidate.Path.StartsWith(oldPrefix) && candidate.Id != folder.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                within.Rebase(oldPrefix, folder.Path);
            }

            affected++;
        }

        foreach (var id in fileIds.Distinct())
        {
            var file = await context.Files.FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
            if (file is null)
            {
                failures.Add(new ItemFailure(id, FileErrorCodes.NotFound, "There is no file with this id in the workspace."));
                continue;
            }

            if (await NameTakenAsync(target?.Id, file.NameKey, file.Id, cancellationToken).ConfigureAwait(false))
            {
                failures.Add(new ItemFailure(id, FileErrorCodes.NameTaken, $"The folder has an item named {file.Name} already."));
                continue;
            }

            file.MoveTo(target?.Id, now);
            affected++;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ItemBatchResponse(affected, failures);
    }

    /// <summary>
    /// Deletes files and folders (FR-FILE-005, 006): a folder with every folder and file within it, a file with the
    /// documents linked to it, whose index records go too; each blob loses the references, and goes when none is left.
    /// </summary>
    public async Task<Result<ItemBatchResponse>> DeleteAsync(DeleteItemsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (fileIds, folderIds) = (request.FileIds ?? [], request.FolderIds ?? []);
        if (fileIds.Count + folderIds.Count is 0 or > MaximumItems)
        {
            return new ValidationError([new("fileIds", $"Name one to {MaximumItems} files and folders.")], FileErrorCodes.Invalid);
        }

        var failures = new List<ItemFailure>();
        var folders = await context.Folders.Where(folder => folderIds.Contains(folder.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        failures.AddRange(folderIds.Distinct().Except(folders.Select(folder => folder.Id)).Select(id => new ItemFailure(id, FileErrorCodes.FolderNotFound, "There is no folder with this id in the workspace.")));
        var files = await context.Files.Where(file => fileIds.Contains(file.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        failures.AddRange(fileIds.Distinct().Except(files.Select(file => file.Id)).Select(id => new ItemFailure(id, FileErrorCodes.NotFound, "There is no file with this id in the workspace.")));

        // Everything within the folders goes with them, the deepest folders first.
        var doomedFolders = new List<Folder>();
        foreach (var folder in folders)
        {
            doomedFolders.AddRange(await context.Folders.Where(candidate => candidate.Path.StartsWith(folder.Path)).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        doomedFolders = [.. doomedFolders.DistinctBy(folder => folder.Id).OrderByDescending(folder => folder.Path.Length)];
        var doomedFolderIds = doomedFolders.Select(folder => (Guid?)folder.Id).ToList();
        files.AddRange(await context.Files.Where(file => doomedFolderIds.Contains(file.FolderId)).ToListAsync(cancellationToken).ConfigureAwait(false));
        files = [.. files.DistinctBy(file => file.Id)];

        var now = timeProvider.GetUtcNow();
        var fileIdSet = files.Select(file => (Guid?)file.Id).ToList();
        var documents = await context.Documents.Where(document => fileIdSet.Contains(document.FileId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var group in documents.GroupBy(document => document.DatasetId))
        {
            if (await context.Datasets.FirstOrDefaultAsync(dataset => dataset.Id == group.Key, cancellationToken).ConfigureAwait(false) is { } dataset)
            {
                await remover.RemoveAsync(dataset, [.. group], cancellationToken).ConfigureAwait(false);
            }
        }

        var blobIds = files.Select(file => file.BlobId).Distinct().ToList();
        var blobsById = await context.Blobs.Where(blob => blobIds.Contains(blob.Id)).ToDictionaryAsync(blob => blob.Id, cancellationToken).ConfigureAwait(false);
        foreach (var file in files)
        {
            if (blobsById.TryGetValue(file.BlobId, out var blob))
            {
                blob.Release(now);
            }
        }

        context.Files.RemoveRange(files);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var folder in doomedFolders)
        {
            context.Folders.Remove(folder);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new ItemBatchResponse(folders.Count + fileIds.Distinct().Count(id => files.Any(file => file.Id == id)), failures);
    }

    /// <summary>
    /// Links files to datasets (FR-FILE-003): for each file and dataset, a document that shares the file's blob, which gains
    /// a reference. A dataset the caller may not edit is a failure of its own; a file linked to a dataset already is not linked twice.
    /// </summary>
    public async Task<Result<LinkFilesResponse>> LinkAsync(LinkFilesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FileIds is not { Count: > 0 and <= MaximumItems } || request.DatasetIds is not { Count: > 0 and <= 32 })
        {
            return new ValidationError([new("fileIds", $"Name one to {MaximumItems} files and one to 32 datasets.")], FileErrorCodes.Invalid);
        }

        var files = await context.Files.Where(file => request.FileIds.Contains(file.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var failures = new List<ItemFailure>(request.FileIds.Distinct().Except(files.Select(file => file.Id)).Select(id => new ItemFailure(id, FileErrorCodes.NotFound, "There is no file with this id in the workspace.")));
        var created = await LinkAsync(files, request.DatasetIds, request.AutoParse, failures, cancellationToken).ConfigureAwait(false);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new LinkFilesResponse([.. created.Select(Documents.ToDto)], failures);
    }

    /// <summary>The documents made by linking files to datasets, not saved yet; the datasets that cannot be linked to are failures.</summary>
    public async Task<List<Document>> LinkAsync(IReadOnlyList<StoredFile> files, IReadOnlyList<DatasetId> datasetIds, bool autoParse, List<ItemFailure> failures, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(datasetIds);
        ArgumentNullException.ThrowIfNull(failures);
        var created = new List<Document>();
        var ids = new IdFactory(timeProvider);
        var now = timeProvider.GetUtcNow();
        var blobIds = files.Select(file => file.BlobId).Distinct().ToList();
        var blobsById = await context.Blobs.Where(blob => blobIds.Contains(blob.Id)).ToDictionaryAsync(blob => blob.Id, cancellationToken).ConfigureAwait(false);
        foreach (var blob in context.Blobs.Local.Where(blob => blobIds.Contains(blob.Id)))
        {
            blobsById[blob.Id] = blob;
        }

        foreach (var datasetId in datasetIds.Distinct())
        {
            var dataset = await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false);
            if (dataset is null || !await permissions.CanAsync(Permission.Read, Ref(dataset), cancellationToken).ConfigureAwait(false))
            {
                failures.Add(new ItemFailure(datasetId.Value, KnowledgeErrors.DatasetNotFound, "There is no dataset with this id."));
                continue;
            }

            if (!await permissions.CanAsync(Permission.Edit, Ref(dataset), cancellationToken).ConfigureAwait(false))
            {
                failures.Add(new ItemFailure(datasetId.Value, PermissionErrorCodes.Forbidden, $"You may not add documents to {dataset.Name}."));
                continue;
            }

            var linkedFileIds = files.Select(file => (Guid?)file.Id).ToList();
            var already = await context.Documents.Where(document => document.DatasetId == datasetId && linkedFileIds.Contains(document.FileId)).Select(document => document.FileId).ToListAsync(cancellationToken).ConfigureAwait(false);
            var added = new List<Document>();
            foreach (var file in files.Where(file => !already.Contains(file.Id)))
            {
                if (!blobsById.TryGetValue(file.BlobId, out var blob))
                {
                    continue;
                }

                var document = Document.Create(DocumentId.New(ids), dataset.WorkspaceId, dataset.Id, blob, file.Name, workspace.User.GetValueOrDefault(), now, file.Id);
                if (document.IsFailure)
                {
                    failures.Add(new ItemFailure(file.Id, document.Error.Code, document.Error.Message));
                    continue;
                }

                blob.AddReference();
                context.Documents.Add(document.Value);
                added.Add(document.Value);
            }

            if (added.Count > 0)
            {
                dataset.RecordUpload([.. added.Select(document => document.Id)], added.Sum(document => document.SizeBytes), autoParse, now);
                created.AddRange(added);
            }
        }

        return created;
    }

    /// <summary>Where a file's content is.</summary>
    public async Task<Result<FileContent>> ContentAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await (from file in context.Files.AsNoTracking()
                           join blob in context.Blobs on file.BlobId equals blob.Id
                           where file.Id == id
                           select new { file.Name, file.WorkspaceId, blob.StorageKey, blob.MediaType, blob.SizeBytes, blob.Sha256 })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? FileNotFound : new FileContent(BlobKey.Parse(found.StorageKey), found.MediaType, found.Name, found.SizeBytes, found.Sha256, found.WorkspaceId);
    }

    /// <summary>Deletes a blob an operation wrote and did not keep.</summary>
    public Task DeleteBlobAsync(BlobKey key, CancellationToken cancellationToken) => blobs.DeleteAsync(key, cancellationToken);

    private static ResourceRef Ref(Dataset dataset) => new(dataset.WorkspaceId, DatasetRefResolver.Kind, dataset.Id.ToString(), dataset.OwnerUserId, dataset.SharingScope);

    private static Error NameTaken(string name) => Error.Conflict(FileErrorCodes.NameTaken, $"The folder has an item named {name} already.");

    private async Task<bool> NameTakenAsync(Guid? folderId, string nameKey, Guid? except, CancellationToken cancellationToken) =>
        await context.Folders.AnyAsync(folder => folder.ParentId == folderId && folder.NameKey == nameKey && folder.Id != except, cancellationToken).ConfigureAwait(false)
        || await context.Files.AnyAsync(file => file.FolderId == folderId && file.NameKey == nameKey && file.Id != except, cancellationToken).ConfigureAwait(false);

    // A name not taken in the folder: the name, or the name with a number before its extension.
    private async Task<string> FreeNameAsync(Guid? folderId, string name, List<StoredFile> pending, CancellationToken cancellationToken)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var candidate = name;
        for (var number = 2; ; number++)
        {
            var key = ItemNames.KeyOf(candidate);
            if (!pending.Any(file => file.FolderId == folderId && file.NameKey == key) && !await NameTakenAsync(folderId, key, null, cancellationToken).ConfigureAwait(false))
            {
                return candidate;
            }

            candidate = $"{stem} ({number}){extension}";
        }
    }

    // The folder of the name within a folder, made when it is not there.
    private async Task<Result<Folder?>> FolderOfAsync(Folder? parent, string name, IdFactory ids, CancellationToken cancellationToken)
    {
        var key = ItemNames.KeyOf(name);
        var parentId = parent?.Id;
        var existing = context.Folders.Local.FirstOrDefault(folder => folder.ParentId == parentId && folder.NameKey == key)
            ?? await context.Folders.FirstOrDefaultAsync(folder => folder.ParentId == parentId && folder.NameKey == key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var created = Folder.Create(ids.NewGuid(), Workspace, parent, name, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Folders.Add(created.Value);
        return created.Value;
    }

    private async Task<List<FolderDto>> BreadcrumbsAsync(Folder folder, CancellationToken cancellationToken)
    {
        var ids = folder.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();
        var found = await context.Folders.AsNoTracking().Where(candidate => ids.Contains(candidate.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.OrderBy(candidate => candidate.Path.Length).Select(candidate => candidate.ToDto())];
    }

    private async Task<List<FileDto>> DtosAsync(IReadOnlyList<StoredFile> files, CancellationToken cancellationToken)
    {
        var fileIds = files.Select(file => (Guid?)file.Id).ToList();
        var links = await context.Documents.AsNoTracking().Where(document => fileIds.Contains(document.FileId)).Select(document => new { document.FileId, document.DatasetId, document.Id }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. files.Select(file => file.ToDto([.. links.Where(link => link.FileId == file.Id).Select(link => new FileLink(link.DatasetId, link.Id))]))];
    }
}
