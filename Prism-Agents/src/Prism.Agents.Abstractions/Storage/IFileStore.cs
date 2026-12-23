using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>The files that runs received or produced (design 02, section 3; ART-1). Content is written and read as a stream; its checksum is
/// verified as it is read. The PostgreSQL store arrives with WP-6.4; the in-memory store keeps the same guards.</summary>
public interface IFileStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Writes a file from a stream, computing its size and SHA-256.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="file">The file's values.</param>
    /// <param name="content">The content, read to its end.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The file as stored.</returns>
    ValueTask<FileRecord> WriteAsync(TenantId tenant, NewFile file, Stream content, CancellationToken ct);

    /// <summary>Reads a file's record.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="file">The file.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The record, or null when the tenant has no such file.</returns>
    ValueTask<FileRecord?> GetAsync(TenantId tenant, FileId file, CancellationToken ct);

    /// <summary>Opens a file's content. The SHA-256 is verified as the last byte is read; a mismatch throws an <see cref="AgentException"/>
    /// with <c>file.corrupt</c>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="file">The file.</param>
    /// <param name="ct">Cancels the open.</param>
    /// <returns>The content.</returns>
    /// <exception cref="FileNotFoundException">The tenant has no such file.</exception>
    ValueTask<Stream> OpenReadAsync(TenantId tenant, FileId file, CancellationToken ct);

    /// <summary>Lists a tenant's files in stable keyset pages.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="query">The filters and the page.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The page.</returns>
    ValueTask<Page<FileRecord>> ListAsync(TenantId tenant, FileQuery query, CancellationToken ct);

    /// <summary>Deletes a file.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="file">The file.</param>
    /// <param name="ct">Cancels the delete.</param>
    /// <returns>A task that completes when the file is gone.</returns>
    ValueTask DeleteAsync(TenantId tenant, FileId file, CancellationToken ct);
}
