using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The file manager's folders for other modules (<see cref="IFileTree"/>, WP-10.6): a folder's files at every depth with
/// their paths, and a file's content. The context's workspace filter confines every read to the current workspace.
/// </summary>
internal sealed class FileTree(KnowledgeDbContext context, FileManager files, IBlobStore blobs) : IFileTree
{
    public async Task<Result<FolderDto>> FolderAsync(Guid folder, CancellationToken cancellationToken)
    {
        var found = await context.Folders.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == folder, cancellationToken).ConfigureAwait(false);
        return found is null ? FileManager.FolderNotFound : found.ToDto();
    }

    public async Task<Result<IReadOnlyList<FileTreeEntry>>> FilesAsync(Guid folder, CancellationToken cancellationToken)
    {
        var root = await context.Folders.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == folder, cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return FileManager.FolderNotFound;
        }

        // The folder and every folder within it, whose paths start with its own.
        var folders = await context.Folders.AsNoTracking().Where(candidate => candidate.Path.StartsWith(root.Path))
            .Select(candidate => new { candidate.Id, candidate.ParentId, candidate.Name })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = folders.ToDictionary(candidate => candidate.Id);
        var ids = folders.Select(candidate => (Guid?)candidate.Id).ToList();
        var stored = await context.Files.AsNoTracking().Where(file => ids.Contains(file.FolderId))
            .Select(file => new { file.Id, file.FolderId, file.Name, file.SizeBytes, file.MediaType, file.UpdatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        string PathOf(Guid? parent, string name)
        {
            var parts = new List<string> { name };
            for (var current = parent; current is { } id && id != folder && byId.TryGetValue(id, out var above); current = above.ParentId)
            {
                parts.Add(above.Name);
            }

            parts.Reverse();
            return string.Join('/', parts);
        }

        return stored.Select(file => new FileTreeEntry(file.Id, PathOf(file.FolderId, file.Name), file.SizeBytes, file.MediaType, file.UpdatedAt))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<Result<Stream>> OpenAsync(Guid file, CancellationToken cancellationToken)
    {
        var content = await files.ContentAsync(file, cancellationToken).ConfigureAwait(false);
        if (content.IsFailure)
        {
            return content.Error;
        }

        return await blobs.OpenReadAsync(content.Value.Key, null, cancellationToken).ConfigureAwait(false);
    }
}
