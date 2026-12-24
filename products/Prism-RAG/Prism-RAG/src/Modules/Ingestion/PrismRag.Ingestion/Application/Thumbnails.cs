using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>The job that makes the thumbnail of one document (FR-PARSE-032); its envelope names the document.</summary>
internal sealed record ThumbnailJob(WorkspaceId Workspace, DocumentId Document) : IJobPayload<ThumbnailJob>
{
    private const string DocumentKey = "document";

    public static string JobType => "ingestion.thumbnail";

    public static ThumbnailJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new ThumbnailJob(envelope.Workspace.GetValueOrDefault(), DocumentId.Parse(envelope.Routing[DocumentKey]));
    }

    public static JobEnvelope Envelope(WorkspaceId workspace, DocumentId document, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = IngestionJob.Queue,
            JobType = JobType,
            Workspace = workspace,
            FairShareKey = workspace.ToString(),
            Routing = new Dictionary<string, string> { [DocumentKey] = document.ToString() },
        };
    }
}

/// <summary>Queues the thumbnail of every uploaded document, whether it is parsed now or later, so that it shows before parsing ends.</summary>
internal sealed class ThumbnailOnUpload(IngestionDbContext context, IJobScheduler jobs, TimeProvider clock) : IIntegrationEventHandler<DocumentsUploaded>
{
    private readonly IdFactory _ids = new(clock);

    public const string Consumer = "ingestion.thumbnail_on_upload";

    public async Task<Result> HandleAsync(DocumentsUploaded integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        foreach (var document in integrationEvent.DocumentIds)
        {
            jobs.Schedule(context, ThumbnailJob.Envelope(integrationEvent.WorkspaceId, document, _ids));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>
/// Makes the thumbnail of a document (FR-PARSE-032): the first renderer of the document's format makes it, in the parser
/// host when it asks for isolation, at most <see cref="MaximumEdge"/> pixels on its longest side; it is stored under the
/// document's images and recorded on the document. A format without a renderer, or a file with nothing to show, keeps the
/// placeholder; so does a file the renderer cannot read, which is logged. A failure that may pass is tried again.
/// </summary>
internal sealed partial class ThumbnailGenerator(
    IDocumentLifecycle documents,
    IBlobStore blobs,
    IEnumerable<IThumbnailRenderer> renderers,
    IServiceProvider services,
    ILogger<ThumbnailGenerator> logger) : IJobHandler<ThumbnailJob>
{
    public const int MaximumEdge = 256;

    public async Task<JobOutcome> HandleAsync(ThumbnailJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using (WorkspaceScope.Begin(payload.Workspace))
        {
            var document = await documents.FindAsync(payload.Document, cancellationToken).ConfigureAwait(false);
            if (document is null)
            {
                return JobOutcome.Completed;
            }

            var extension = string.Concat(Path.GetExtension(document.Name).TrimStart('.').Select(char.ToLowerInvariant));
            var renderer = renderers.FirstOrDefault(candidate => candidate.Descriptor.Formats.Contains(extension, StringComparer.OrdinalIgnoreCase));
            if (renderer is null)
            {
                return JobOutcome.Completed;
            }

            renderer = services.GetService<ParserExecution>()?.For(renderer) ?? renderer;
            Thumbnail? thumbnail;
            try
            {
                var source = await blobs.OpenReadAsync(BlobKey.Parse(document.StorageKey), null, cancellationToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    thumbnail = await renderer.RenderAsync(new ThumbnailRequest(new SourceFileInfo(document.Name, extension, document.SizeBytes, document.MediaType), source, MaximumEdge), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (TransientPortException exception)
            {
                return JobOutcome.Retry(exception.Message);
            }
            catch (PermanentPortException exception)
            {
                LogNoThumbnail(logger, payload.Document, exception.Message);
                return JobOutcome.Completed;
            }

            if (thumbnail is null)
            {
                return JobOutcome.Completed;
            }

            var bytes = thumbnail.Data.ToArray();
            var key = BlobKey.DocumentImage(payload.Workspace, payload.Document, Convert.ToHexStringLower(SHA256.HashData(bytes)), thumbnail.MediaType == "image/png" ? "png" : "jpg");
            using (var content = new MemoryStream(bytes, writable: false))
            {
                await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = thumbnail.MediaType }, cancellationToken).ConfigureAwait(false);
            }

            await documents.SetThumbnailAsync(payload.Document, key.ToString(), cancellationToken).ConfigureAwait(false);
            return JobOutcome.Completed;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No thumbnail was made of document {Document}; it keeps the placeholder: {Reason}")]
    private static partial void LogNoThumbnail(ILogger logger, DocumentId document, string reason);
}
