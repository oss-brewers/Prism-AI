using System.Security.Cryptography;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Client;

/// <summary>How <see cref="DatasetOperations.UploadAsync(string, Stream, string, UploadOptions?, CancellationToken)"/> sends a file.</summary>
public sealed class UploadOptions
{
    /// <summary>Whether the new document is parsed at once.</summary>
    public bool AutoParse { get; init; }

    /// <summary>The size of each part in bytes; 8 MiB, or the deployment's largest part when that is smaller, when not given.</summary>
    public long? PartSize { get; init; }

    /// <summary>How many times one part is sent before the upload stops with an <see cref="UploadInterruptedException"/>; 3 by default.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>
    /// The session of an earlier upload of the same file to carry on with, such as one a process that stopped began:
    /// the parts the deployment holds already are read from the file but not sent again.
    /// </summary>
    public Guid? UploadId { get; init; }
}

/// <summary>How <see cref="DocumentOperations.WaitForIngestionAsync"/> waits.</summary>
public sealed class IngestionWaitOptions
{
    /// <summary>The time between two looks at the document; one second by default.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long to wait before giving up with a <see cref="TimeoutException"/>; until cancelled when not given.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The clock the wait is measured with; the system's when not given.</summary>
    public TimeProvider? TimeProvider { get; init; }
}

/// <summary>The ingestion of a document ended without success: it failed, or was cancelled.</summary>
public sealed class IngestionFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IngestionFailedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What happened.</param>
    public IngestionFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The cause.</param>
    public IngestionFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a document and the run that ended it.</summary>
    /// <param name="document">The document as it was last read.</param>
    /// <param name="run">The document's last ingestion run that failed, when there is one.</param>
    public IngestionFailedException(DocumentDto document, IngestionRunDto? run)
        : base(MessageOf(document, run))
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Run = run;
    }

    /// <summary>The document as it was last read, with its status (<c>failed</c> or <c>cancelled</c>).</summary>
    public DocumentDto? Document { get; }

    /// <summary>The run that failed, with its stage and error, when the deployment still lists it.</summary>
    public IngestionRunDto? Run { get; }

    /// <summary>Why the run failed, as the run says it.</summary>
    public string? Error => Run?.Error;

    private static string MessageOf(DocumentDto document, IngestionRunDto? run)
    {
        ArgumentNullException.ThrowIfNull(document);
        var reason = run?.Error is { Length: > 0 } error ? $": {error}" : ".";
        var stage = run?.Stage is { Length: > 0 } at ? $" at {at}" : string.Empty;
        return $"The ingestion of {document.Name} ({document.Id}) ended {document.Status}{stage}{reason}";
    }
}

/// <summary>
/// An upload stopped at a part that could not be sent. The session stays until it expires: upload the same file again
/// with <see cref="UploadOptions.UploadId"/> set to <see cref="UploadId"/>, and only the parts the deployment lacks are sent.
/// </summary>
public sealed class UploadInterruptedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public UploadInterruptedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What happened.</param>
    public UploadInterruptedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The cause.</param>
    public UploadInterruptedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for the session and the part that could not be sent.</summary>
    /// <param name="uploadId">The upload session, to resume.</param>
    /// <param name="partNumber">The part that could not be sent.</param>
    /// <param name="innerException">The last failure.</param>
    public UploadInterruptedException(Guid uploadId, int partNumber, Exception innerException)
        : base($"The upload {uploadId} stopped at part {partNumber}; upload the file again with this upload id to resume it.", innerException)
    {
        UploadId = uploadId;
        PartNumber = partNumber;
    }

    /// <summary>The upload session, to pass as <see cref="UploadOptions.UploadId"/>.</summary>
    public Guid UploadId { get; }

    /// <summary>The part that could not be sent.</summary>
    public int PartNumber { get; }
}

/// <summary>Datasets beyond the generated API: a file sent in parts that resumes after a failed part.</summary>
public sealed class DatasetOperations
{
    /// <summary>The part size when none is given.</summary>
    public const long DefaultPartSize = 8L * 1024 * 1024;

    private readonly PrismRagClient _client;

    internal DatasetOperations(PrismRagClient client) => _client = client;

    /// <summary>Uploads a file to a dataset through a resumable upload session.</summary>
    /// <param name="datasetId">The dataset.</param>
    /// <param name="path">The file.</param>
    /// <param name="options">The part size, the retries and whether to parse at once.</param>
    /// <param name="cancellationToken">Stops the upload; the session stays until it expires, and can be resumed.</param>
    /// <returns>The new document.</returns>
    public async Task<DocumentDto> UploadFileAsync(string datasetId, string path, UploadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = File.OpenRead(path);
        await using (file.ConfigureAwait(false))
        {
            return await UploadAsync(datasetId, file, Path.GetFileName(path), options, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Uploads the content of a stream to a dataset in parts (design document 07, section 1.5). A part that fails is
    /// sent again, after the session is read to see whether it arrived, up to <see cref="UploadOptions.MaxAttempts"/>
    /// times; the parts that arrived are never sent twice. The whole content's SHA-256 is computed on the way and checked
    /// by the deployment when the parts are put together.
    /// </summary>
    /// <param name="datasetId">The dataset.</param>
    /// <param name="content">The file's content, read once from its current position.</param>
    /// <param name="fileName">The file's name, which decides whether its type is allowed.</param>
    /// <param name="options">The part size, the retries, the session to resume and whether to parse at once.</param>
    /// <param name="cancellationToken">Stops the upload; the session stays until it expires, and can be resumed.</param>
    /// <returns>The new document.</returns>
    public async Task<DocumentDto> UploadAsync(string datasetId, Stream content, string fileName, UploadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datasetId);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        options ??= new UploadOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxAttempts, 1);
        var uploads = _client.V1.Datasets[datasetId].Uploads;
        var session = options.UploadId is { } resumed
            ? await uploads[resumed].GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
            : await uploads.PostAsync(new CreateUploadRequest { FileName = fileName, Size = content.CanSeek ? content.Length - content.Position : null }, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (session?.Id is not { } uploadId)
        {
            throw new InvalidOperationException("The deployment answered without an upload session.");
        }

        var largest = session.MaxPartBytes is > 0 and var max ? max : DefaultPartSize;
        var partSize = (int)Math.Min(Math.Min(options.PartSize ?? DefaultPartSize, largest), Array.MaxLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(partSize, 1);
        var received = Received(session);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[partSize];
        for (var number = 1; ; number++)
        {
            var read = await content.ReadAtLeastAsync(buffer, partSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (read == 0 && number > 1)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
            if (received.GetValueOrDefault(number) != read)
            {
                received = await SendPartAsync(datasetId, uploadId, number, buffer, read, options.MaxAttempts, cancellationToken).ConfigureAwait(false);
            }

            if (read < partSize)
            {
                break;
            }
        }

        var document = await uploads[uploadId].Complete.PostAsync(
            new CompleteUploadRequest { Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()), AutoParse = options.AutoParse },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return document ?? throw new InvalidOperationException("The deployment answered without the new document.");
    }

    private static Dictionary<int, long> Received(UploadSessionDto session) =>
        (session.Parts ?? []).Where(part => part.Number is not null).ToDictionary(part => part.Number!.Value, part => part.Size ?? -1);

    // Sends one part; after a failure that may have left it stored, the session says whether it arrived before it is sent again.
    private async Task<Dictionary<int, long>> SendPartAsync(string datasetId, Guid uploadId, int number, byte[] buffer, int length, int attempts, CancellationToken cancellationToken)
    {
        var upload = _client.V1.Datasets[datasetId].Uploads[uploadId];
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var part = new MemoryStream(buffer, 0, length, writable: false);
                var session = await upload.Parts[number].PutAsync(part, cancellationToken: cancellationToken).ConfigureAwait(false);
                return session is null ? [] : Received(session);
            }
            catch (Exception failure) when (attempt < attempts && Transient(failure) && !cancellationToken.IsCancellationRequested)
            {
                var session = await upload.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var received = session is null ? [] : Received(session);
                if (received.GetValueOrDefault(number) == length)
                {
                    return received;
                }
            }
            catch (Exception failure) when (Transient(failure) && !cancellationToken.IsCancellationRequested)
            {
                throw new UploadInterruptedException(uploadId, number, failure);
            }
        }
    }

    private static bool Transient(Exception failure) => failure switch
    {
        HttpRequestException or IOException => true,
        TaskCanceledException => true,
        Problem problem => problem.ResponseStatusCode is >= 500 or 408 or 429,
        _ => false,
    };
}

/// <summary>Documents beyond the generated API: waiting for an ingestion to end.</summary>
public sealed class DocumentOperations
{
    private static readonly string[] _finished = ["succeeded", "failed", "cancelled"];

    private readonly PrismRagClient _client;

    internal DocumentOperations(PrismRagClient client) => _client = client;

    /// <summary>
    /// Waits until a document's ingestion ends, reading the document at each interval. Answers the document when it
    /// succeeded; throws an <see cref="IngestionFailedException"/> with the failed run's stage and error when it failed or
    /// was cancelled, and a <see cref="TimeoutException"/> when the timeout passes first.
    /// </summary>
    /// <param name="datasetId">The document's dataset.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="options">The interval, the timeout and the clock.</param>
    /// <param name="cancellationToken">Stops waiting; the ingestion goes on.</param>
    /// <returns>The document, ingested.</returns>
    public async Task<DocumentDto> WaitForIngestionAsync(string datasetId, string documentId, IngestionWaitOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datasetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        options ??= new IngestionWaitOptions();
        var clock = options.TimeProvider ?? TimeProvider.System;
        var until = options.Timeout is { } timeout ? clock.GetUtcNow() + timeout : (DateTimeOffset?)null;
        var dataset = _client.V1.Datasets[datasetId];
        while (true)
        {
            var document = await dataset.Documents[documentId].GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The deployment answered without the document {documentId}.");
            if (Array.IndexOf(_finished, document.Status) >= 0)
            {
                if (document.Status == "succeeded")
                {
                    return document;
                }

                var runs = await dataset.IngestionRuns.GetAsync(request => request.QueryParameters.Limit = 200, cancellationToken).ConfigureAwait(false);
                var run = (runs?.Items ?? [])
                    .Where(item => item.DocumentId == documentId && item.Status == document.Status)
                    .OrderByDescending(item => item.CreatedAt)
                    .FirstOrDefault();
                throw new IngestionFailedException(document, run);
            }

            if (until is { } deadline && clock.GetUtcNow() >= deadline)
            {
                throw new TimeoutException($"The ingestion of {document.Name} ({documentId}) had not ended after {options.Timeout}; it is {document.Status}.");
            }

            await Task.Delay(options.PollInterval, clock, cancellationToken).ConfigureAwait(false);
        }
    }
}
