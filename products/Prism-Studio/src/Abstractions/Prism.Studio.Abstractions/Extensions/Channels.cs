using System.Collections.Frozen;
using System.Text.Json;

namespace Prism.Studio.Extensions;

/// <summary>How messages reach a channel.</summary>
public enum ChannelTransport
{
    /// <summary>The messaging service calls Studio's webhook of the channel.</summary>
    Webhook = 0,

    /// <summary>Studio holds a connection to the messaging service open, in the role <c>channels</c>.</summary>
    LongLived = 1,
}

/// <summary>What a chat platform is (moved from Prism-RAG's channel port; L01, section 8): how it is reached, its limits and what it can show.</summary>
public sealed record ChannelDescriptor
{
    /// <summary>The platform's identifier, such as <c>slack</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name people see.</summary>
    public required string DisplayName { get; init; }

    /// <summary>How messages reach it.</summary>
    public required ChannelTransport Transport { get; init; }

    /// <summary>The JSON Schema of a channel's settings; a property with <c>"format": "secret"</c> is kept in the secret store, never with the
    /// channel.</summary>
    public JsonElement ConfigSchema { get; init; } = JsonElement.Parse("""{"type":"object"}""");

    /// <summary>The longest message the platform accepts, in characters. A longer answer is split.</summary>
    public int MaximumMessageLength { get; init; } = 4000;

    /// <summary>Whether the platform shows Markdown; otherwise an answer is made plain.</summary>
    public bool SupportsMarkdown { get; init; }

    /// <summary>Whether a message that was sent can be edited, which lets an answer be shown while it is written.</summary>
    public bool SupportsMessageEdit { get; init; }

    /// <summary>Whether a message can carry buttons; otherwise their links are written into the text.</summary>
    public bool SupportsButtons { get; init; }
}

/// <summary>A configured channel as its plugin is given it: the settings, and the secret settings read from the secret store at the moment of
/// use.</summary>
/// <param name="ChannelId">The channel's identifier in Studio.</param>
/// <param name="Settings">The settings, as the platform's schema describes them, without the secret ones.</param>
public sealed record ChannelConfig(string ChannelId, JsonElement Settings)
{
    /// <summary>The settings the schema marks as secret, by name.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>A message a person sent through a platform.</summary>
public sealed record InboundMessage
{
    /// <summary>The platform's identifier of the message; a repeat of it is answered once.</summary>
    public required string MessageId { get; init; }

    /// <summary>The conversation at the platform: a direct chat, a group or a thread. Each is one session of the app.</summary>
    public required string ConversationKey { get; init; }

    /// <summary>The sender at the platform.</summary>
    public required string SenderId { get; init; }

    /// <summary>The text.</summary>
    public required string Text { get; init; }

    /// <summary>When the platform received it.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>The sender's name, for display.</summary>
    public string? SenderName { get; init; }

    /// <summary>Whether the message was sent to the app alone or names it.</summary>
    public bool IsAddressedToAssistant { get; init; } = true;
}

/// <summary>A button of a message: a label and the address it opens.</summary>
/// <param name="Label">What it says.</param>
/// <param name="Url">The address it opens, such as the inbox item of a request.</param>
public sealed record ChannelButton(string Label, Uri Url);

/// <summary>A message Studio sends through a platform.</summary>
/// <param name="ConversationKey">The conversation at the platform.</param>
/// <param name="Text">The text.</param>
public sealed record OutboundMessage(string ConversationKey, string Text)
{
    /// <summary>The platform's identifier of the message this one answers.</summary>
    public string? ReplyToMessageId { get; init; }

    /// <summary>Its buttons, which a platform without buttons is not given: their links are in the text instead.</summary>
    public IReadOnlyList<ChannelButton> Buttons { get; init; } = [];
}

/// <summary>A message that was sent, as its platform names it, so that it can be edited.</summary>
/// <param name="ConversationKey">The conversation at the platform.</param>
/// <param name="MessageId">The platform's identifier of the message; null when the platform gives none.</param>
public sealed record SentMessage(string ConversationKey, string? MessageId);

/// <summary>A call a platform made to a channel's webhook.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path.</param>
/// <param name="Body">The body as it was received, which a signature check needs.</param>
public sealed record InboundHttpRequest(string Method, string Path, ReadOnlyMemory<byte> Body)
{
    /// <summary>The headers; names are compared without regard to case.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The values of the query string.</summary>
    public IReadOnlyDictionary<string, string> Query { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>What Studio answers a webhook call with.</summary>
/// <param name="StatusCode">The HTTP status.</param>
/// <param name="Body">The body, when there is one.</param>
/// <param name="ContentType">The media type of the body.</param>
public sealed record WebhookReply(int StatusCode, string? Body = null, string? ContentType = null)
{
    /// <summary>A call that was accepted.</summary>
    public static WebhookReply Accepted { get; } = new(200);

    /// <summary>A call that failed verification: it is not the platform's.</summary>
    public static WebhookReply Unauthorized { get; } = new(401);

    /// <summary>A reply with a body, as a platform's verification handshake asks for.</summary>
    public static WebhookReply Text(string body, string contentType = "text/plain") => new(200, body, contentType);
}

/// <summary>A fault of a channel's settings.</summary>
/// <param name="Field">The setting.</param>
/// <param name="Message">What is wrong, for people.</param>
public sealed record ChannelIssue(string Field, string Message);

/// <summary>Whether a channel's settings are complete and the platform accepts them.</summary>
/// <param name="Issues">What is wrong; empty when nothing is.</param>
public sealed record ChannelValidation(IReadOnlyList<ChannelIssue> Issues)
{
    /// <summary>Settings without a fault.</summary>
    public static ChannelValidation Valid { get; } = new([]);

    /// <summary>Whether nothing is wrong.</summary>
    public bool IsValid => Issues.Count == 0;

    /// <summary>Settings with faults.</summary>
    public static ChannelValidation Invalid(params ChannelIssue[] issues) => new(issues);
}

/// <summary>Why a platform's call failed, which says whether trying again can help.</summary>
public enum ChannelFailureKind
{
    /// <summary>The platform could not be reached or failed for now: try again.</summary>
    Transient,

    /// <summary>The platform asks to wait: try again after <see cref="ChannelFailureException.RetryAfter"/>.</summary>
    Throttled,

    /// <summary>The platform refused the call for good.</summary>
    Permanent,

    /// <summary>The platform refused the channel's credentials.</summary>
    Authentication,
}

/// <summary>A failed call to a platform.</summary>
public sealed class ChannelFailureException : Exception
{
    /// <summary>A failure of a kind.</summary>
    public ChannelFailureException(ChannelFailureKind kind, string message, Exception? inner = null)
        : base(message, inner) => Kind = kind;

    /// <summary>A failure.</summary>
    public ChannelFailureException()
        : this(ChannelFailureKind.Transient, "The platform's call failed.")
    {
    }

    /// <summary>A failure with a message.</summary>
    public ChannelFailureException(string message)
        : this(ChannelFailureKind.Transient, message)
    {
    }

    /// <summary>A failure with a message and its cause.</summary>
    public ChannelFailureException(string message, Exception inner)
        : this(ChannelFailureKind.Transient, message, inner)
    {
    }

    /// <summary>Why it failed.</summary>
    public ChannelFailureKind Kind { get; }

    /// <summary>How long the platform asked to wait, for a throttled call.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Whether trying again can succeed.</summary>
    public bool IsRetryable => Kind is ChannelFailureKind.Transient or ChannelFailureKind.Throttled;
}

/// <summary>Where a channel hands over the messages it receives.</summary>
public interface IChannelInbox
{
    /// <summary>Hands over a message. It returns as soon as the message is recorded, not when it is answered.</summary>
    Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken);
}

/// <summary>Connects an app of kind <c>channel</c> to a chat platform (moved from Prism-RAG's channel port; L01, section 8; L07, section 10). Studio
/// calls it from the inbound path (verify and parse) and from the job that follows a run (send, and edit where the platform can).</summary>
public interface IChatChannel
{
    /// <summary>What the platform is.</summary>
    ChannelDescriptor Descriptor { get; }

    /// <summary>Checks the settings, and that the platform can be reached with them.</summary>
    Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken);

    /// <summary>Opens the connection of a long-lived transport; disposing what is returned closes it. A <see cref="IChannelConnection"/> tells when
    /// it ends.</summary>
    Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken);

    /// <summary>Handles a webhook call: verifies that it is the platform's (<see cref="WebhookReply.Unauthorized"/> when not), hands its message
    /// to the inbox and says what to answer.</summary>
    Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken);

    /// <summary>Sends a message; what is returned names it for an edit.</summary>
    Task<SentMessage> SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken);

    /// <summary>Replaces the text of a message that was sent, where <see cref="ChannelDescriptor.SupportsMessageEdit"/> says the platform can.</summary>
    Task EditAsync(ChannelConfig config, SentMessage sent, OutboundMessage message, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"The platform {Descriptor.Id} cannot edit a message.");

    /// <summary>The address of a sender in the platform's directory, for a workspace that links it to its members; null when the platform gives
    /// none.</summary>
    Task<string?> SenderEmailAsync(ChannelConfig config, string senderId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

/// <summary>A long-lived connection that tells when it has ended: closed, or faulted with the reason when the platform dropped it, so that the role
/// <c>channels</c> makes it again.</summary>
public interface IChannelConnection : IAsyncDisposable
{
    /// <summary>Completes when the connection ends; faulted with the reason when the platform dropped it.</summary>
    Task Completion { get; }
}
