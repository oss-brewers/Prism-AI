using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Storage;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// An upload sent in parts, each stored as a temporary blob, until it is completed or expires (design document 07,
/// section 1.5): a large file survives a dropped connection by sending again only the part that was cut off.
/// </summary>
internal sealed class UploadSession : IWorkspaceOwned
{
    private UploadSession()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>The parts received, by number.</summary>
    public List<UploadPart> Parts { get; private set; } = [];

    public static UploadSession Create(Guid id, WorkspaceId workspace, DatasetId dataset, string fileName, UserId createdBy, DateTimeOffset now, TimeSpan lifetime) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        DatasetId = dataset,
        FileName = fileName,
        CreatedBy = createdBy,
        CreatedAt = Times.Stored(now),
        ExpiresAt = Times.Stored(now + lifetime),
    };

    /// <summary>The temporary key of a part.</summary>
    public BlobKey PartKey(int number) => BlobKey.Temporary(WorkspaceId, $"upload-{Id:N}-{number:D5}");

    /// <summary>Records a part, replacing one of the same number that was sent before.</summary>
    public void Received(int number, long size) => Parts = [.. Parts.Where(part => part.Number != number).Append(new UploadPart(number, size)).OrderBy(part => part.Number)];
}

/// <summary>Creates upload sessions, takes their parts, and completes or aborts them.</summary>
internal sealed class ResumableUploadService(KnowledgeDbContext context, IBlobStore blobs, DocumentUploader uploader, IWorkspaceContext workspace, IOptions<UploadOptions> options, TimeProvider timeProvider)
{
    /// <summary>How long a session lasts unless it is completed.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>The largest part.</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;

    /// <summary>The most parts of one upload.</summary>
    public const int MaxParts = 10_000;

    public async Task<Result<UploadSessionDto>> CreateAsync(DatasetId datasetId, CreateUploadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var name = Path.GetFileName(request.FileName ?? string.Empty).Trim();
        if (name.Length == 0 || !options.Value.Allows(name))
        {
            return new ValidationError([new("fileName", $"'{request.FileName}' is not a type of file the deployment accepts.")], DocumentErrorCodes.TypeNotAllowed);
        }

        if (request.Size > options.Value.MaxFileBytes)
        {
            return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, $"The file is larger than the {options.Value.MaxFileBytes} bytes the deployment accepts.");
        }

        var session = UploadSession.Create(new IdFactory(timeProvider).NewGuid(), dataset.WorkspaceId, dataset.Id, name, workspace.User.GetValueOrDefault(), timeProvider.GetUtcNow(), Lifetime);
        context.UploadSessions.Add(session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToDto(session);
    }

    public async Task<Result<UploadSessionDto>> GetAsync(DatasetId datasetId, Guid uploadId, CancellationToken cancellationToken) =>
        await FindAsync(datasetId, uploadId, cancellationToken).ConfigureAwait(false) is { } session ? ToDto(session) : NotFound;

    /// <summary>Stores a part, streamed, never above the largest part or the largest file.</summary>
    public async Task<Result<UploadSessionDto>> PutPartAsync(DatasetId datasetId, Guid uploadId, int number, Stream content, CancellationToken cancellationToken)
    {
        if (await FindAsync(datasetId, uploadId, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        if (number is < 1 or > MaxParts)
        {
            return new ValidationError([new("number", $"A part's number is 1 to {MaxParts}.")], UploadErrorCodes.PartInvalid);
        }

        var others = session.Parts.Where(part => part.Number != number).Sum(part => part.Size);
        var limit = Math.Min(MaxPartBytes, options.Value.MaxFileBytes - others);
        using var counted = new HashingStream(content, limit);
        try
        {
            await blobs.PutAsync(session.PartKey(number), counted, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException failure) when (failure.StatusCode == Microsoft.AspNetCore.Http.StatusCodes.Status413PayloadTooLarge)
        {
            await blobs.DeleteAsync(session.PartKey(number), CancellationToken.None).ConfigureAwait(false);
            return Error.PayloadTooLarge(DocumentErrorCodes.TooLarge, $"A part has at most {MaxPartBytes} bytes, and the file at most {options.Value.MaxFileBytes}.");
        }

        session.Received(number, counted.BytesRead);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToDto(session);
    }

    /// <summary>Composes the parts, in order, into a document, if they run from 1 without a gap and have the hash given.</summary>
    public async Task<Result<DocumentDto>> CompleteAsync(DatasetId datasetId, Guid uploadId, CompleteUploadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(datasetId, uploadId, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        if (session.Parts.Count == 0 || session.Parts.Select(part => part.Number).SequenceEqual(Enumerable.Range(1, session.Parts.Count)) is false)
        {
            return new ValidationError([new("parts", "Send the parts numbered from 1, with no number missing, before completing the upload.")], UploadErrorCodes.PartInvalid);
        }

        var keys = session.Parts.Select(part => session.PartKey(part.Number)).ToList();
        await using var composed = new PartsStream(blobs, keys);
        var uploaded = await uploader.UploadAsync(datasetId, OneAsync(new UploadedFile(session.FileName, composed)), request.AutoParse, request.Sha256, cancellationToken).ConfigureAwait(false);
        if (uploaded.IsFailure)
        {
            return uploaded.Error;
        }

        await RemoveAsync(session, keys, cancellationToken).ConfigureAwait(false);
        return uploaded.Value[0];
    }

    public async Task<Result<bool>> AbortAsync(DatasetId datasetId, Guid uploadId, CancellationToken cancellationToken)
    {
        if (await FindAsync(datasetId, uploadId, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        await RemoveAsync(session, [.. session.Parts.Select(part => session.PartKey(part.Number))], cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static Error NotFound { get; } = Error.NotFound(UploadErrorCodes.NotFound, "There is no upload with this id in the dataset, or it expired.");

    private static UploadSessionDto ToDto(UploadSession session) => new(session.Id, session.DatasetId, session.FileName, MaxPartBytes, session.Parts, session.ExpiresAt);

    private static async IAsyncEnumerable<UploadedFile> OneAsync(UploadedFile file)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return file;
    }

    private async Task<UploadSession?> FindAsync(DatasetId datasetId, Guid uploadId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await context.UploadSessions.FirstOrDefaultAsync(session => session.Id == uploadId && session.DatasetId == datasetId && session.ExpiresAt > now, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveAsync(UploadSession session, IReadOnlyList<BlobKey> parts, CancellationToken cancellationToken)
    {
        foreach (var key in parts)
        {
            await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }

        context.UploadSessions.Remove(session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The parts of an upload, read one after another as one stream; each is opened when the one before it ends.</summary>
internal sealed class PartsStream(IBlobStore blobs, IReadOnlyList<BlobKey> parts) : Stream
{
    private Stream? _current;
    private int _next;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (_current is null)
            {
                if (_next == parts.Count)
                {
                    return 0;
                }

                _current = await blobs.OpenReadAsync(parts[_next++], range: null, cancellationToken).ConfigureAwait(false);
            }

            var read = await _current.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                return read;
            }

            await _current.DisposeAsync().ConfigureAwait(false);
            _current = null;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The parts are read asynchronously.");

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        if (_current is not null)
        {
            await _current.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _current?.Dispose();
        }

        base.Dispose(disposing);
    }
}
