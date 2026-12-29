using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Channels;

/// <summary>A message of a platform that a worker of the <c>channels</c> queue answers.</summary>
/// <param name="Workspace">The channel's workspace.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Message">The platform's message.</param>
/// <param name="Since">When it was first queued, after which a busy conversation is waited on for an hour at most.</param>
public sealed record ChannelMessageJob(WorkspaceId Workspace, Guid Channel, InboundMessage Message, DateTimeOffset Since)
{
    /// <summary>The queue of the channels' jobs.</summary>
    public const string Queue = "channels";

    /// <summary>The kind of a message's job.</summary>
    public const string Kind = "channel.message";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The job's request.</summary>
    public JobRequest ToRequest(DateTimeOffset? availableAt = null) =>
        new(Queue, Kind, JsonSerializer.SerializeToElement(new { channel = Channel, message = Message, since = Since }, Json)) { AvailableAt = availableAt, FairKey = Workspace.Value };

    /// <summary>The message of a leased job.</summary>
    public static ChannelMessageJob Read(LeasedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var p = job.Payload;
        return new ChannelMessageJob(new WorkspaceId(job.Workspace!), p.GetProperty("channel").GetGuid(), p.GetProperty("message").Deserialize<InboundMessage>(Json)!,
            p.GetProperty("since").GetDateTimeOffset());
    }
}

/// <summary>
/// The inbox of a channel (L07, section 10): a message the platform delivers is recorded once, by the platform's identifier of it, through the
/// inbox table, and queued to be answered, so that a webhook is answered at once and a connection is not held up; a platform's retry of the same
/// message queues nothing. A group's message that does not address the app is left alone unless the channel answers every message.
/// </summary>
public sealed class ChannelInbox(IInbox inbox, IJobQueue jobs, Channel channel, TimeProvider time) : IChannelInbox
{
    /// <summary>The consumer of the inbox table.</summary>
    public const string Consumer = "channels.inbound";

    /// <summary>The inbox's identifier of a platform's message of a channel.</summary>
    public static Guid MessageKey(Guid channel, string messageId)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{channel:N}\n{messageId}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <inheritdoc />
    public async Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if ((!message.IsAddressedToAssistant && channel.GroupMode != ChannelModes.All) || string.IsNullOrWhiteSpace(message.Text))
        {
            return;
        }

        using var scope = WorkspaceScope.Begin(channel.Workspace);
        await inbox.ProcessOnceAsync(Consumer, MessageKey(channel.Id, message.MessageId),
            async ct => await jobs.EnqueueAsync(new ChannelMessageJob(channel.Workspace, channel.Id, message, time.GetUtcNow()).ToRequest(), ct), cancellationToken);
    }
}

/// <summary>
/// A platform's call to a channel's webhook (L07, section 10): the channel is found by its identifier alone, since the platform knows nothing else;
/// an enabled one's platform verifies the call (<c>401</c> when it is not the platform's), reads its message and hands it to the channel's inbox,
/// and the platform is answered at once. An unknown or disabled channel is <c>404</c>.
/// </summary>
public sealed class ChannelWebhookReceiver(ChannelStore store, ChannelCatalog catalog, ChannelSecrets secrets, IInbox inbox, IJobQueue jobs, TimeProvider time)
{
    /// <summary>The most bytes of a call's body that are read.</summary>
    public const int MaximumBytes = 1024 * 1024;

    /// <summary>Handles a call.</summary>
    public async Task<WebhookReply> ReceiveAsync(Guid channelId, InboundHttpRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await store.WorkspaceOfAsync(channelId, ct) is not { } workspace
            || await store.GetAsync(workspace, channelId, ct) is not { Enabled: true } channel
            || catalog.Find(channel.Platform) is not { } platform)
        {
            return new WebhookReply(404);
        }

        return await platform.HandleWebhookAsync(await secrets.ConfigAsync(channel, ct), request, new ChannelInbox(inbox, jobs, channel, time), ct);
    }
}
