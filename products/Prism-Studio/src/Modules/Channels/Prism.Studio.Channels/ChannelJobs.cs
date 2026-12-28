using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Channels;

/// <summary>A run that a worker of the <c>channels</c> queue follows back to its platform's conversation.</summary>
/// <param name="Workspace">The channel's workspace.</param>
/// <param name="Channel">The channel.</param>
/// <param name="App">The channel's app.</param>
/// <param name="Run">The run.</param>
/// <param name="Component">The component that runs it, which names its inbox items.</param>
/// <param name="Conversation">The conversation at the platform.</param>
/// <param name="ReplyTo">The platform's message it answers.</param>
/// <param name="Since">When it was first followed.</param>
public sealed record ChannelFollowJob(WorkspaceId Workspace, Guid Channel, Guid App, RunId Run, RunComponent Component, string Conversation, string? ReplyTo, DateTimeOffset Since)
{
    /// <summary>The kind of a follow's job.</summary>
    public const string Kind = "channel.follow";

    /// <summary>The last event already handled, for a job that continues an earlier one's.</summary>
    public string? LastEventId { get; init; }

    /// <summary>The job's request.</summary>
    public JobRequest ToRequest(DateTimeOffset? availableAt = null) =>
        new(ChannelMessageJob.Queue, Kind, JsonSerializer.SerializeToElement(new
        {
            channel = Channel,
            app = App,
            run = Run.Value,
            component = AppKinds.Name(Component),
            conversation = Conversation,
            replyTo = ReplyTo,
            since = Since,
            lastEventId = LastEventId,
        }))
        { AvailableAt = availableAt, FairKey = Workspace.Value };

    /// <summary>The follow of a leased job.</summary>
    public static ChannelFollowJob Read(LeasedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var p = job.Payload;
        string? Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new ChannelFollowJob(new WorkspaceId(job.Workspace!), p.GetProperty("channel").GetGuid(), p.GetProperty("app").GetGuid(), new RunId(Text("run")!),
            AppKinds.Parse<RunComponent>(Text("component")!), Text("conversation")!, Text("replyTo"), p.GetProperty("since").GetDateTimeOffset())
        {
            LastEventId = Text("lastEventId"),
        };
    }
}

/// <summary>
/// The work of the <c>channels</c> queue (L07, section 10). A message's job: the conversation's session found or begun, the sender as a visitor of
/// the app or, where the channel links the platform's directory, as the member with its address; then a detached run of the channel's app with the
/// trigger <c>channel</c>, or the answer to the one question its session's run waits on; a conversation whose run is busy is waited on, a moment at a
/// time, for an hour at most; a refusal is a short apology with its code. A follow's job: the run's events made into the platform's messages, for a
/// slice of time at most, the rest handed to a job of its own, so that a run that waits for a decision holds no worker.
/// </summary>
public sealed partial class ChannelWork(ChannelStore store, ChannelCatalog catalog, ChannelSecrets secrets, IChannelRuns apps, IJobQueue jobs, ILeaseStore leases,
    ChannelReplier replier, ChannelOptions options, TimeProvider time, ILogger<ChannelWork> logger)
{

    private static readonly TimeSpan Again = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Patience = TimeSpan.FromHours(1);

    /// <summary>Answers a message: starts its run, or answers its run's question, and queues the run's follow.</summary>
    public async Task MessageAsync(ChannelMessageJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await store.GetAsync(job.Workspace, job.Channel, ct) is not { Enabled: true } channel || catalog.Find(channel.Platform) is not { } platform)
        {
            return;
        }

        var config = await secrets.ConfigAsync(channel, ct);
        var message = job.Message;
        var conversation = await store.ConversationAsync(job.Workspace, channel.Id, message.ConversationKey, ct);

        // A conversation's first messages that arrive at once begin one session: the first takes the conversation, the others wait for it.
        if (conversation.Session is not null)
        {
            await TurnAsync(job, channel, platform, config, conversation, ct);
            return;
        }

        // Each job holds the lease as itself, so that two jobs of one instance do not share it.
        var lease = $"channels.conversation:{conversation.Id:N}";
        var holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";
        if (!await leases.TryAcquireAsync(lease, holder, TimeSpan.FromMinutes(1), ct))
        {
            await PostponeAsync(job, ct);
            return;
        }

        try
        {
            // Read again under the lease: another message may have begun the session meanwhile.
            conversation = await store.ConversationAsync(job.Workspace, channel.Id, message.ConversationKey, ct);
            await TurnAsync(job, channel, platform, config, conversation, ct);
        }
        finally
        {
            await leases.ReleaseAsync(lease, holder, CancellationToken.None);
        }
    }

    private async Task PostponeAsync(ChannelMessageJob job, CancellationToken ct)
    {
        using var scope = WorkspaceScope.Begin(job.Workspace);
        await jobs.EnqueueAsync(job.ToRequest(time.GetUtcNow() + Again), ct);
    }

    private async Task TurnAsync(ChannelMessageJob job, Channel channel, IChatChannel platform, ChannelConfig config, ChannelConversation conversation, CancellationToken ct)
    {
        var message = job.Message;
        var started = await apps.TurnAsync(new ChannelTurn(job.Workspace, channel.App, $"channel:{channel.Id:N}:{message.ConversationKey}", message.Text, KeyOf(channel.Id, message.MessageId))
        {
            Session = conversation.Session,
            Member = channel.Identity == ChannelModes.Directory ? await MemberAsync(channel, platform, config, message.SenderId, ct) : null,
        }, ct);
        if (started.IsFailure)
        {
            var error = started.Error!;
            if (error.Code == StudioErrors.SessionBusy && time.GetUtcNow() - job.Since < Patience)
            {
                // The conversation's run is still answering: its next message waits for it.
                await PostponeAsync(job, ct);
                return;
            }

            LogRefused(logger, channel.Id, error.Code);
            var text = error.Code == StudioErrors.SessionWaiting
                ? "The conversation waits for a decision in the inbox; it goes on once that is made."
                : null;
            if (text is not null)
            {
                await platform.SendAsync(config, new OutboundMessage(message.ConversationKey, text) { ReplyToMessageId = message.MessageId }, ct);
            }
            else
            {
                await replier.ApologiseAsync(platform, config, channel.Id, message.ConversationKey, message.MessageId, error.Code, ct);
            }

            return;
        }

        var turn = started.Value!;
        if (conversation.Session != turn.Session)
        {
            await store.SetSessionAsync(job.Workspace, conversation.Id, turn.Session, ct);
        }

        if (!turn.Answered)
        {
            using var scope = WorkspaceScope.Begin(job.Workspace);
            await jobs.EnqueueAsync(new ChannelFollowJob(job.Workspace, channel.Id, channel.App, turn.Run, turn.Component, message.ConversationKey, message.MessageId, time.GetUtcNow())
                .ToRequest(), ct);
        }
    }

    /// <summary>Follows a run into its conversation, for a slice of time; the rest is a job of its own.</summary>
    public async Task FollowAsync(ChannelFollowJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await store.GetAsync(job.Workspace, job.Channel, ct) is not { Enabled: true } channel || catalog.Find(channel.Platform) is not { } platform)
        {
            return;
        }

        var config = await secrets.ConfigAsync(channel, ct);
        var target = new ReplyTarget(channel.Id, job.Conversation, job.ReplyTo, request => InboxLink(job.Workspace, job.Component, job.Run, request));
        using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct);
        slice.CancelAfter(options.FollowSlice);
        var progress = await replier.ReplyAsync(platform, config, target, apps.FollowAsync(job.Workspace, channel.App, job.Run, job.LastEventId, slice.Token), slice.Token);
        if (!progress.Ended && time.GetUtcNow() - job.Since < options.FollowLimit)
        {
            // The run waits, or the slice ran out: a job of its own takes up from the last event handled.
            using var scope = WorkspaceScope.Begin(job.Workspace);
            var next = job with { LastEventId = progress.LastEventId ?? job.LastEventId };
            var delay = TimeSpan.FromSeconds(slice.IsCancellationRequested ? 0 : 30);
            await jobs.EnqueueAsync(next.ToRequest(time.GetUtcNow() + delay), ct);
        }
    }

    /// <summary>The address of a request's inbox item in the web client (L09, section 3.4; L10).</summary>
    public Uri? InboxLink(WorkspaceId workspace, RunComponent component, RunId run, string request)
    {
        var queue = component == RunComponent.Workflow ? InboxIds.Workflow : InboxIds.Agents;
        var path = $"/w/{workspace.Value}/inbox/{Uri.EscapeDataString(InboxIds.For(queue, run, request))}";
        return options.PublicBaseUrl is { } root ? new Uri(root, path) : null;
    }

    /// <summary>The idempotency key of a platform's message of a channel: one run however often the platform sends it.</summary>
    public static string KeyOf(Guid channel, string messageId) =>
        "channel:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{channel:N}\n{messageId}")))[..40];

    // The member with the address the platform's directory gives the sender, as themselves with their role's permissions; null for a visitor.
    private async Task<Principal?> MemberAsync(Channel channel, IChatChannel platform, ChannelConfig config, string sender, CancellationToken ct)
    {
        if (await platform.SenderEmailAsync(config, sender, ct) is not { Length: > 0 } email || await store.MemberByEmailAsync(channel.Workspace, email, ct) is not { } member)
        {
            return null;
        }

        return new Principal(channel.Workspace, "user:" + member.User.ToString("D"), PrincipalKind.User).WithPermissions(PermissionMap.For(member.Role));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Channel {Channel} could not start a run for a message ({Code}).")]
    private static partial void LogRefused(ILogger logger, Guid channel, string code);
}

/// <summary>The service that leases the <c>channels</c> queue's jobs and does them, a few at a time, renewing each job's lease while it runs.</summary>
public sealed partial class ChannelWorker(IJobQueue jobs, ChannelWork work, TimeProvider time, ILogger<ChannelWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Leases and does one batch; how many jobs it took.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(ChannelMessageJob.Queue, _worker, 8, Lease, ct);
        await Task.WhenAll(leased.Select(job => RunAsync(job, ct)));
        return leased.Count;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int taken;
            try
            {
                taken = await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, Guid.Empty, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
            }
        }
    }

    private async Task RunAsync(LeasedJob job, CancellationToken ct)
    {
        using var renewing = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewal = RenewAsync(job.Id, renewing.Token);
        try
        {
            using (WorkspaceScope.Begin(new WorkspaceId(job.Workspace!)))
            {
                if (job.Kind == ChannelFollowJob.Kind)
                {
                    await work.FollowAsync(ChannelFollowJob.Read(job), ct);
                }
                else
                {
                    await work.MessageAsync(ChannelMessageJob.Read(job), ct);
                }
            }

            await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFailed(logger, job.Id, exception.GetType().Name);
            await jobs.FailAsync(job.Id, _worker, job.Attempts < 3 ? time.GetUtcNow().AddSeconds(15 * job.Attempts) : null, CancellationToken.None);
        }
        finally
        {
            await renewing.CancelAsync();
            await renewal;
        }
    }

    // Renews a job's lease until it is done, however long following its run takes.
    private async Task RenewAsync(Guid job, CancellationToken done)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Lease / 3, time, done);
                if (!await jobs.RenewAsync(job, _worker, Lease, done))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The job is done.
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A job of the channels' queue ({Job}) failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, Guid job, string error);
}
