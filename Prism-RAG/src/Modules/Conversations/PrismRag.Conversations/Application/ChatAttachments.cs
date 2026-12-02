using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Context;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Documents;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

/// <summary>The files a question names: the documents' texts and the images, in the order they were named.</summary>
internal sealed record AttachedFiles(IReadOnlyList<AttachedText> Texts, IReadOnlyList<AttachedImage> Images)
{
    public static AttachedFiles None { get; } = new([], []);
}

/// <summary>
/// Files attached to the conversations of an assistant (FR-CHAT-013): a document is read by the parser its format selects
/// when it is uploaded, and only its text is used, for the questions that name it; an image is kept for a model that reads
/// images. They are the uploader's, for that assistant only, and no dataset is touched.
/// </summary>
internal sealed class ChatAttachments(ConversationsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, IServiceProvider services, IOptions<CompletionOptions> options, TimeProvider timeProvider)
{
    private static readonly Error _notFound = Error.NotFound(CompletionErrors.AttachmentNotFound, "There is no attachment of this id that is yours, for this assistant.");

    /// <summary>Uploads a file for the caller's conversations with their assistant, or a visitor's when one is given.</summary>
    public async Task<Result<ChatAttachmentDto>> UploadAsync(WorkspaceId workspaceId, AssistantId assistantId, string? name, string? mediaType, Stream content, CancellationToken cancellationToken, UserId? actor = null, string? externalUser = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if ((actor ?? workspace.User) is not { } user || await context.Assistants.Live().AnyAsync(assistant => assistant.Id == assistantId && assistant.OwnerUserId == user, cancellationToken).ConfigureAwait(false) is false)
        {
            return Assistants.NotFound;
        }

        var fileName = Path.GetFileName(name ?? string.Empty);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > ChatAttachment.MaximumNameLength)
        {
            return new ValidationError([new("name", $"Give the file's name, with its extension, of at most {ChatAttachment.MaximumNameLength} characters.")], CompletionErrors.AttachmentUnreadable);
        }

        var limit = options.Value.MaximumAttachmentBytes;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return Error.PayloadTooLarge(CompletionErrors.AttachmentUnreadable, $"An attachment has at most {limit} bytes.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        if (buffer.Length == 0)
        {
            return new ValidationError([new("body", "Send the file as the body.")], CompletionErrors.AttachmentUnreadable);
        }

        var id = new IdFactory(timeProvider).NewGuid();
        var type = string.IsNullOrWhiteSpace(mediaType) ? "application/octet-stream" : mediaType.Split(';')[0].Trim();
        var key = BlobKey.Artifact(workspaceId, $"chat-attachment-{id:N}", "content");
        string? text = null;
        if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            var parsed = await ReadAsync(workspaceId, id, fileName, type, buffer.ToArray(), cancellationToken).ConfigureAwait(false);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            text = parsed.Value;
        }

        buffer.Position = 0;
        await blobs.PutAsync(key, buffer, new BlobPutOptions { ContentType = type }, cancellationToken).ConfigureAwait(false);
        var attachment = new ChatAttachment(id, workspaceId, assistantId, user, externalUser, fileName, type, buffer.Length, key.Value, text, timeProvider.GetUtcNow());
        context.Attachments.Add(attachment);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(attachment);
    }

    /// <summary>An attachment of the caller's, or of the visitor given.</summary>
    public async Task<Result<ChatAttachmentDto>> GetAsync(AssistantId assistantId, Guid id, CancellationToken cancellationToken, UserId? actor = null, string? externalUser = null) =>
        await Owned(context, actor ?? workspace.User, assistantId, externalUser).AsNoTracking().FirstOrDefaultAsync(attachment => attachment.Id == id, cancellationToken).ConfigureAwait(false) is { } found
            ? Dto(found)
            : _notFound;

    /// <summary>
    /// The files a question names, of the caller's (or the visitor's) for the assistant: every id must be one, or the
    /// question is refused; an image's bytes are read from the store.
    /// </summary>
    public static async Task<Result<AttachedFiles>> ForQuestionAsync(IServiceProvider services, AssistantId assistant, string? externalUser, IReadOnlyList<string>? ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (ids is not { Count: > 0 })
        {
            return AttachedFiles.None;
        }

        var wanted = new List<Guid>();
        foreach (var text in ids)
        {
            if (!Guid.TryParse(text, out var id))
            {
                return _notFound;
            }

            wanted.Add(id);
        }

        var context = services.GetRequiredService<ConversationsDbContext>();
        var user = services.GetRequiredService<IWorkspaceContext>().User;
        var found = await Owned(context, user, assistant, externalUser).AsNoTracking().Where(attachment => wanted.Contains(attachment.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (found.Count != wanted.Distinct().Count())
        {
            return _notFound;
        }

        var blobs = services.GetRequiredService<IBlobStore>();
        var texts = new List<AttachedText>();
        var images = new List<AttachedImage>();
        foreach (var attachment in wanted.Distinct().Select(id => found.Single(candidate => candidate.Id == id)))
        {
            if (attachment.IsImage)
            {
                await using var stream = await blobs.OpenReadAsync(BlobKey.Parse(attachment.BlobKey), null, cancellationToken).ConfigureAwait(false);
                using var bytes = new MemoryStream();
                await stream.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);
                images.Add(new AttachedImage(attachment.Name, attachment.MediaType, bytes.ToArray()));
            }
            else
            {
                texts.Add(new AttachedText(attachment.Name, attachment.Text ?? string.Empty));
            }
        }

        return new AttachedFiles(texts, images);
    }

    // The text of a document, read by the parser its format selects.
    private async Task<Result<string>> ReadAsync(WorkspaceId workspaceId, Guid id, string fileName, string mediaType, byte[] content, CancellationToken cancellationToken)
    {
#pragma warning disable CA1308 // File extensions are compared in lower case, as the parsers declare their formats.
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
#pragma warning restore CA1308
        var file = new SourceFileInfo(fileName, extension, content.LongLength, mediaType);
        var parser = new ParserSelector(new ParserRegistry(services.GetServices<IDocumentParser>())).Select(file, new ParserOptions());
        if (parser is null)
        {
            return Error.Unprocessable(CompletionErrors.AttachmentUnreadable, $"No parser reads files of the format '{extension}'.");
        }

        using var stream = new MemoryStream(content, writable: false);
        var parsed = await parser.ParseAsync(
            new ParseRequest { Workspace = workspaceId, Document = DocumentId.FromGuid(id), File = file, Content = stream },
            new Progress<StageProgress>(),
            cancellationToken).ConfigureAwait(false);
        return TextOf(parsed);
    }

    /// <summary>The text of a parsed document: its blocks' text, a blank line between them.</summary>
    public static string TextOf(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = new StringBuilder();
        foreach (var block in document.Blocks)
        {
            var piece = block switch
            {
                HeadingBlock heading => heading.Text,
                ParagraphBlock paragraph => paragraph.Text,
                ListItemBlock item => item.Text,
                CodeBlock code => code.Text,
                MediaSegmentBlock segment => segment.Text,
                FormulaBlock formula => formula.Text ?? formula.Latex,
                FigureBlock figure => figure.Caption ?? figure.Description ?? figure.OcrText,
                TableBlock table => table.Caption is { } caption ? $"{caption}\n{table.Html}" : table.Html,
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(piece))
            {
                text.Append(text.Length == 0 ? string.Empty : "\n\n").Append(piece);
            }
        }

        return text.ToString();
    }

    private static IQueryable<ChatAttachment> Owned(ConversationsDbContext context, UserId? user, AssistantId assistant, string? externalUser)
    {
        if (user is not { } owner)
        {
            return context.Attachments.Where(_ => false);
        }

        var own = context.Attachments.Where(attachment => attachment.AssistantId == assistant && attachment.CreatedBy == owner);
        return externalUser is null ? own.Where(attachment => attachment.ExternalUser == null) : own.Where(attachment => attachment.ExternalUser == externalUser);
    }

    private static ChatAttachmentDto Dto(ChatAttachment attachment) =>
        new(attachment.Id, attachment.Name, attachment.MediaType, attachment.SizeBytes, attachment.IsImage ? "image" : "document", attachment.CreatedAt);
}
