using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Storage;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

/// <summary>A new avatar for an assistant: the image as the request streams it.</summary>
internal sealed record SetAssistantAvatarCommand(WorkspaceId Workspace, AssistantId Assistant, Stream Image) : ICommand<VersionedAssistant>;

internal sealed record RemoveAssistantAvatarCommand(WorkspaceId Workspace, AssistantId Assistant) : ICommand<VersionedAssistant>;

internal sealed record GetAssistantAvatarQuery(WorkspaceId Workspace, AssistantId Assistant) : IQuery<AvatarImage>;

/// <summary>An avatar to serve: its bytes, its media type, and the key of its version, which is its entity tag.</summary>
internal sealed record AvatarImage(byte[] Content, string MediaType, string Version);

/// <summary>
/// The avatars of assistants (FR-CHAT-001): a PNG, JPEG or WebP image of at most 4 MB, known by its first bytes and not by
/// what the request says it is. Each image is stored under a key of its own and the one it replaces is removed.
/// </summary>
internal static class AssistantAvatars
{
    /// <summary>The largest image, 4 MB.</summary>
    public const int MaximumBytes = 4 * 1024 * 1024;

    /// <summary>The kind of resource in the avatar's key.</summary>
    public const string Kind = "assistant";

    /// <summary>The media type of an image by its first bytes, or null for one that is not a PNG, JPEG or WebP image.</summary>
    public static string? MediaTypeOf(ReadOnlySpan<byte> image) => image switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
        _ => null,
    };

    /// <summary>Reads an image of at most <see cref="MaximumBytes"/>, or null for a larger one.</summary>
    public static async Task<byte[]?> ReadAsync(Stream image, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        int read;
        while ((read = await image.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    /// <summary>Removes an avatar's image; one already gone is no failure.</summary>
    public static async Task RemoveAsync(IBlobStore blobs, string? blob, CancellationToken cancellationToken)
    {
        if (blob is not null && BlobKey.TryParse(blob, out var key))
        {
            await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A key for a new image of the assistant's avatar.</summary>
    public static BlobKey NewKey(WorkspaceId workspace, AssistantId assistant, IdFactory ids) =>
        BlobKey.Avatar(workspace, Kind, assistant.ToString(), ids.NewGuid().ToString("N"));
}

internal sealed class SetAssistantAvatarHandler(ConversationsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, TimeProvider timeProvider) : ICommandHandler<SetAssistantAvatarCommand, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(SetAssistantAvatarCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        if (await AssistantAvatars.ReadAsync(command.Image, cancellationToken).ConfigureAwait(false) is not { } image)
        {
            return Error.PayloadTooLarge(ConversationsErrors.AvatarInvalid, "The image is larger than 4 MB.");
        }

        if (AssistantAvatars.MediaTypeOf(image) is not { } mediaType)
        {
            return new ValidationError([new("avatar", "The avatar is a PNG, JPEG or WebP image.")], ConversationsErrors.AvatarInvalid);
        }

        var key = AssistantAvatars.NewKey(command.Workspace, assistant.Id, new IdFactory(timeProvider));
        using (var content = new MemoryStream(image, writable: false))
        {
            await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
        }

        var replaced = assistant.AvatarBlob;
        assistant.ChangeAvatar(key.Value, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await AssistantAvatars.RemoveAsync(blobs, replaced, cancellationToken).ConfigureAwait(false);
        return Assistants.Versioned(context, assistant);
    }
}

internal sealed class RemoveAssistantAvatarHandler(ConversationsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, TimeProvider timeProvider) : ICommandHandler<RemoveAssistantAvatarCommand, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(RemoveAssistantAvatarCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        if (assistant.AvatarBlob is not { } removed)
        {
            return Assistants.Versioned(context, assistant);
        }

        assistant.ChangeAvatar(null, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await AssistantAvatars.RemoveAsync(blobs, removed, cancellationToken).ConfigureAwait(false);
        return Assistants.Versioned(context, assistant);
    }
}

internal sealed class GetAssistantAvatarHandler(ConversationsDbContext context, IWorkspaceContext workspace, IBlobStore blobs) : IQueryHandler<GetAssistantAvatarQuery, AvatarImage>
{
    private static readonly Error _none = Error.NotFound(ConversationsErrors.AvatarNotFound, "The assistant has no avatar.");

    public async Task<Result<AvatarImage>> HandleAsync(GetAssistantAvatarQuery query, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, query.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        if (assistant.AvatarBlob is not { } blob || !BlobKey.TryParse(blob, out var key) || await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is null)
        {
            return _none;
        }

        var stream = await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            var image = buffer.ToArray();
            return new AvatarImage(image, AssistantAvatars.MediaTypeOf(image) ?? "application/octet-stream", key.Value[(key.Value.LastIndexOf('/', StringComparison.Ordinal) + 1)..]);
        }
    }
}
