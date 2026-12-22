using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Domain;

/// <summary>
/// A file attached to a conversation of an assistant (FR-CHAT-013): a document whose text was read when it was uploaded,
/// or an image. It is its uploader's, for that assistant only, and is never added to a dataset.
/// </summary>
internal sealed class ChatAttachment : IWorkspaceOwned
{
    public const int MaximumNameLength = 255;

    public ChatAttachment(Guid id, WorkspaceId workspaceId, AssistantId assistantId, UserId createdBy, string? externalUser, string name, string mediaType, long sizeBytes, string blobKey, string? text, DateTimeOffset createdAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        AssistantId = assistantId;
        CreatedBy = createdBy;
        ExternalUser = externalUser;
        Name = name;
        MediaType = mediaType;
        SizeBytes = sizeBytes;
        BlobKey = blobKey;
        Text = text;
        CreatedAt = createdAt;
    }

    private ChatAttachment()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public AssistantId AssistantId { get; private set; }

    /// <summary>The member who uploaded it, or the assistant's owner for a visitor of its public page.</summary>
    public UserId CreatedBy { get; private set; }

    /// <summary>The visitor it is for, as their conversations are (<see cref="Conversation.ExternalUser"/>).</summary>
    public string? ExternalUser { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string MediaType { get; private set; } = "application/octet-stream";

    public long SizeBytes { get; private set; }

    public string BlobKey { get; private set; } = string.Empty;

    /// <summary>The document's text, read once when it was uploaded; null for an image.</summary>
    public string? Text { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Whether it is an image, which a model with vision reads as image content.</summary>
    public bool IsImage => MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}
