using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Abstractions.Channels;

/// <summary>How messages reach a channel.</summary>
public enum ChannelTransport
{
    /// <summary>The messaging service calls a webhook of the platform.</summary>
    Webhook = 0,

    /// <summary>The platform holds a connection to the messaging service open.</summary>
    LongLived = 1,
}

/// <summary>What a channel is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChannelDescriptor
{
    /// <summary>The id of the channel, for example <c>slack</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>How messages reach it.</summary>
    public required ChannelTransport Transport { get; init; }

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument ConfigSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>The longest message the service accepts, in characters. A longer answer is split.</summary>
    public int MaximumMessageLength { get; init; } = 4000;

    /// <summary>True when the service renders Markdown.</summary>
    public bool SupportsMarkdown { get; init; }

    /// <summary>True when a message that was sent can be edited, which lets an answer be streamed.</summary>
    public bool SupportsMessageEdit { get; init; }
}

/// <summary>The settings of one configured channel.</summary>
/// <param name="ChannelId">The id of the configured channel in the platform.</param>
/// <param name="Settings">The settings, as the channel's schema describes them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChannelConfig(string ChannelId, JsonElement Settings)
{
    /// <summary>
    /// The reference to the token or signing secret. For a channel whose schema marks settings as secret
    /// (<c>"format": "secret"</c>), the platform keeps those settings here, together, as one JSON object by name.
    /// </summary>
    public SecretRef? Credential { get; init; }
}

/// <summary>A message a user sent through a channel.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record InboundMessage
{
    /// <summary>The id the service gave the message. The platform ignores a repeat.</summary>
    public required string MessageId { get; init; }

    /// <summary>The conversation at the service: a direct chat, a group or a thread.</summary>
    public required string ConversationKey { get; init; }

    /// <summary>The sender at the service.</summary>
    public required string SenderId { get; init; }

    /// <summary>The text.</summary>
    public required string Text { get; init; }

    /// <summary>When the service received it.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>The name of the sender, for display.</summary>
    public string? SenderName { get; init; }

    /// <summary>True when the message was sent to the assistant alone or names it.</summary>
    public bool IsAddressedToAssistant { get; init; } = true;

    /// <summary>Files sent with the message, already stored.</summary>
    public IReadOnlyList<BlobRef> Attachments { get; init; } = [];
}

/// <summary>A message the platform sends through a channel.</summary>
/// <param name="ConversationKey">The conversation at the service.</param>
/// <param name="Text">The text.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OutboundMessage(string ConversationKey, string Text)
{
    /// <summary>The message this one answers.</summary>
    public string? ReplyToMessageId { get; init; }

    /// <summary>Files to send with the message.</summary>
    public IReadOnlyList<BlobRef> Attachments { get; init; } = [];
}

/// <summary>A call a messaging service made to a webhook of the platform.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path after the webhook root.</param>
/// <param name="Body">The body as it was received, which a signature check needs.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record InboundHttpRequest(string Method, string Path, ReadOnlyMemory<byte> Body)
{
    /// <summary>The headers. Names are compared without regard to case.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The query string values.</summary>
    public IReadOnlyDictionary<string, string> Query { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>What the platform answers a webhook call with.</summary>
/// <param name="StatusCode">The HTTP status.</param>
/// <param name="Body">The body, when there is one.</param>
/// <param name="ContentType">The media type of the body.</param>
public sealed record WebhookReply(int StatusCode, string? Body = null, string? ContentType = null)
{
    /// <summary>The reply for a call that was accepted.</summary>
    public static WebhookReply Accepted { get; } = new(200);

    /// <summary>The reply for a call whose signature did not match.</summary>
    public static WebhookReply Unauthorized { get; } = new(401);

    /// <summary>A reply with a body, as a service's verification handshake asks for.</summary>
    public static WebhookReply Text(string body, string contentType = "text/plain") => new(200, body, contentType);
}

/// <summary>Where a channel hands over the messages it receives.</summary>
public interface IChannelInbox
{
    /// <summary>Hands over a message. It returns as soon as the message is stored, not when it is answered.</summary>
    Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken);
}

/// <summary>Connects an assistant to a messaging service.</summary>
public interface IChatChannel
{
    /// <summary>What the channel is.</summary>
    ChannelDescriptor Descriptor { get; }

    /// <summary>Checks the settings and that the service can be reached with them.</summary>
    Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken);

    /// <summary>Opens the connection of a long-lived transport. Disposing what is returned closes it.</summary>
    Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken);

    /// <summary>Handles a webhook call: checks its signature, hands any message to the inbox and says what to answer.</summary>
    Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken);

    /// <summary>Sends a message.</summary>
    Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// A long-lived connection that tells when it has ended: when it was closed, or, faulted, when the platform dropped it.
/// A channel's <see cref="IChatChannel.ConnectAsync"/> may return one, so that the platform's runtime reconnects it.
/// </summary>
public interface IChannelConnection : IAsyncDisposable
{
    /// <summary>Completes when the connection ends; faulted with the reason when the platform dropped it.</summary>
    Task Completion { get; }
}
