using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Common;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.Agents.Contracts;
using PrismRag.Channels.Contracts;
using PrismRag.Channels.Domain;
using PrismRag.Channels.Infrastructure;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Application;

/// <summary>The chat platforms the plugins bring (FR-CH-002).</summary>
internal sealed class ChannelCatalog(IEnumerable<IChatChannel> channels)
{
    public IChatChannel? Find(string? id) => channels.FirstOrDefault(channel => string.Equals(channel.Descriptor.Id, id?.Trim(), StringComparison.Ordinal));

    public IReadOnlyList<ChannelPluginDto> List() =>
        [.. channels.OrderBy(channel => channel.Descriptor.DisplayName, StringComparer.OrdinalIgnoreCase).Select(channel => new ChannelPluginDto(
            channel.Descriptor.Id,
            channel.Descriptor.DisplayName,
            channel.Descriptor.Transport == ChannelTransport.LongLived ? "long_lived" : "webhook",
            channel.Descriptor.MaximumMessageLength,
            channel.Descriptor.SupportsMarkdown,
            channel.Descriptor.ConfigSchema.Root))];
}

/// <summary>
/// The channels of a workspace (FR-CH-001, FR-CH-005): made with settings checked against their plugin's schema and a
/// secret kept in the secret store, changed, enabled and disabled, deleted with their conversations; only the
/// workspace's owners and admins reach them, as the routes require.
/// </summary>
internal sealed class ChannelService(ChannelsDbContext context, ChannelCatalog catalog, ISecretStore secrets, IWorkspaceContext workspace, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound(ChannelErrors.NotFound, "The channel does not exist in the workspace.");

    public static string SecretName(Guid channel) => $"channel/{channel:N}";

    public async Task<IReadOnlyList<ChannelDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await context.Channels.AsNoTracking().OrderBy(channel => channel.Name).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(channel => channel.ToDto())];

    public async Task<Result<ChannelDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.Channels.AsNoTracking().FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is { } channel ? channel.ToDto() : NotFound;

    public async Task<Result<ChannelDto>> CreateAsync(ChannelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A channel is made by a user in a workspace.");
        }

        if (catalog.Find(request.PluginId) is not { } plugin)
        {
            return Unknown(request.PluginId);
        }

        var created = Channel.Create(IdFactory.System.NewGuid(), current, user, request, clock.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        var kept = await KeepAsync(created.Value, plugin, request, cancellationToken).ConfigureAwait(false);
        if (kept.IsFailure)
        {
            return kept.Error;
        }

        context.Channels.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return created.Value.ToDto();
    }

    public async Task<Result<ChannelDto>> UpdateAsync(Guid id, ChannelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Channels.FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is not { } channel)
        {
            return NotFound;
        }

        if (catalog.Find(channel.PluginId) is not { } plugin)
        {
            return Unknown(channel.PluginId);
        }

        var replaced = channel.Replace(request, clock.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        var kept = await KeepAsync(channel, plugin, request, cancellationToken).ConfigureAwait(false);
        if (kept.IsFailure)
        {
            return kept.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return channel.ToDto();
    }

    public async Task<Result<ChannelDto>> EnableAsync(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        if (await context.Channels.FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is not { } channel)
        {
            return NotFound;
        }

        if (enabled && catalog.Find(channel.PluginId) is { } plugin)
        {
            var outcome = await plugin.ValidateAsync(Config(channel), cancellationToken).ConfigureAwait(false);
            if (!outcome.IsValid)
            {
                return new ValidationError(outcome.Issues.Select(issue => new KeyValuePair<string, string>(issue.Field, issue.Message)), ChannelErrors.Invalid);
            }
        }

        channel.Enable(enabled, clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return channel.ToDto();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.Channels.FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is not { } channel)
        {
            return NotFound;
        }

        context.Channels.Remove(channel);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (channel.SecretRef is { } reference)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    public async Task<Result<ChannelRuntimeDto>> RuntimeAsync(Guid id, CancellationToken cancellationToken) =>
        await context.Channels.AsNoTracking().FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is { } channel ? channel.Runtime.ToDto() : NotFound;

    /// <summary>The configuration the plugin is given: the settings and the secret's reference.</summary>
    public static ChannelConfig Config(Channel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new ChannelConfig(channel.Id.ToString(), channel.Settings) { Credential = channel.SecretRef is { } reference ? new SecretRef(reference) : null };
    }

    private static ValidationError Unknown(string? plugin) => new([new("pluginId", $"No enabled channel plugin is '{plugin}'.")], ChannelErrors.PluginUnknown);

    private async Task<Result> KeepAsync(Channel channel, IChatChannel plugin, ChannelRequest request, CancellationToken cancellationToken)
    {
        var faults = JsonSchemaChecker.Check(plugin.Descriptor.ConfigSchema.Root, channel.Settings).ToList();
        if (faults.Count > 0)
        {
            return new ValidationError(faults.Select(fault => new KeyValuePair<string, string>("settings", fault)), ChannelErrors.Invalid);
        }

        var fields = SecretFields(plugin.Descriptor.ConfigSchema.Root);
        var given = channel.TakeSecrets(fields);
        string? value = null;
        if (fields.Count > 0 && (given.Count > 0 || request.Secret is { Length: > 0 }))
        {
            var merged = await KeptSecretsAsync(channel, cancellationToken).ConfigureAwait(false);
            foreach (var (name, secret) in given)
            {
                merged[name] = secret;
            }

            if (request.Secret is { Length: > 0 } single)
            {
                merged["secret"] = single.Trim();
            }

            value = JsonSerializer.Serialize(merged);
        }
        else if (request.Secret is { Length: > 0 } secret)
        {
            value = secret.Trim();
        }

        if (value is not null)
        {
            var reference = await secrets.StoreAsync(SecretScope.ForWorkspace(channel.WorkspaceId), SecretName(channel.Id), value, cancellationToken).ConfigureAwait(false);
            channel.KeepSecret(reference.Value, clock.GetUtcNow());
        }

        return Result.Success();
    }

    /// <summary>The top-level settings a plugin's schema marks as secret (<c>"format": "secret"</c>).</summary>
    public static IReadOnlyCollection<string> SecretFields(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == "secret")
                .Select(property => property.Name)]
            : [];

    // The secrets kept before as one JSON object, so that a change that leaves a secret out keeps it.
    private async Task<Dictionary<string, string>> KeptSecretsAsync(Channel channel, CancellationToken cancellationToken)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        if (channel.SecretRef is not { } reference)
        {
            return kept;
        }

        var value = await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.String))
                {
                    kept[property.Name] = property.Value.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            // A secret kept as one value has no named fields to keep.
        }

        return kept;
    }
}

/// <summary>
/// A platform's webhook request (FR-CH-006): the channel is found by its id alone, across workspaces, since the platform
/// knows nothing else; an enabled one's plugin then verifies and reads the request in the channel's workspace.
/// </summary>
internal sealed class ChannelWebhookReceiver(SystemScope system, IServiceScopeFactory scopes)
{
    public async Task<WebhookReply> ReceiveAsync(Guid channelId, InboundHttpRequest request, CancellationToken cancellationToken)
    {
        Channel? channel;
        using (system.Begin("A platform's webhook names its channel by its id only."))
        {
            await using var lookup = scopes.CreateAsyncScope();
            channel = await lookup.ServiceProvider.GetRequiredService<ChannelsDbContext>().Channels.AcrossWorkspaces().AsNoTracking()
                .FirstOrDefaultAsync(candidate => candidate.Id == channelId, cancellationToken).ConfigureAwait(false);
        }

        if (channel is not { Enabled: true })
        {
            return new WebhookReply(404);
        }

        using (WorkspaceScope.Begin(channel.WorkspaceId))
        {
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetRequiredService<ChannelCatalog>().Find(channel.PluginId) is not { } plugin)
            {
                return new WebhookReply(404);
            }

            var inbox = new ChannelInbox(scopes, channel.Id, channel.WorkspaceId, channel.GroupMode);
            return await plugin.HandleWebhookAsync(ChannelService.Config(channel), request, inbox, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>A message a platform sent to a channel, which a worker of the <c>channels</c> queue answers.</summary>
internal sealed record ChannelMessageJob(WorkspaceId Workspace, Guid Channel, InboundMessage Message) : IJobPayload<ChannelMessageJob>
{
    public const string Queue = "channels";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static string JobType => "channels.message";

    public static ChannelMessageJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new ChannelMessageJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing["channel"]), JsonSerializer.Deserialize<InboundMessage>(envelope.Routing["message"], _json)!);
    }

    /// <summary>Schedules the answer of a message, once per message of the platform.</summary>
    public static void Schedule(IJobScheduler jobs, DbContext context, WorkspaceId workspace, Guid channel, InboundMessage message)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(message);
        jobs.Schedule(context, Envelope(workspace, channel, message), new EnqueueOptions { DeduplicationKey = $"channels.message:{channel:N}:{message.MessageId}" });
    }

    /// <summary>
    /// Schedules the answer again for when its conversation is free. It has no deduplication key: the job that puts it off
    /// still holds the message's own, under which the new one would be dropped.
    /// </summary>
    public void Postpone(IJobScheduler jobs, DbContext context, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        jobs.Schedule(context, Envelope(Workspace, Channel, Message), new EnqueueOptions { Delay = delay });
    }

    private static JobEnvelope Envelope(WorkspaceId workspace, Guid channel, InboundMessage message) => new()
    {
        JobId = IdFactory.System.NewGuid().ToString("N"),
        Queue = Queue,
        JobType = JobType,
        Workspace = workspace,
        FairShareKey = workspace.ToString(),
        Routing = new Dictionary<string, string>(StringComparer.Ordinal) { ["channel"] = channel.ToString(), ["message"] = JsonSerializer.Serialize(message, _json) },
    };
}

/// <summary>
/// The inbox of a channel (FR-CH-003, FR-CH-004): a message the platform delivers is queued to be answered, so that a
/// webhook is answered at once and a long-lived connection is not held up; a group message that does not mention the
/// assistant is left alone unless the channel answers every message.
/// </summary>
internal sealed class ChannelInbox(IServiceScopeFactory scopes, Guid channel, WorkspaceId workspace, string groupMode) : IChannelInbox
{
    public async Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!message.IsAddressedToAssistant && groupMode != GroupModes.All)
        {
            return;
        }

        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ChannelsDbContext>();
            ChannelMessageJob.Schedule(scope.ServiceProvider.GetRequiredService<IJobScheduler>(), context, workspace, channel, message);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The answer of a message (FR-CH-003, FR-CH-004): the platform's conversation is found, or begun, with the session that
/// answers it; the channel's assistant or agent answers as the user who made the channel, in the session; and the answer
/// is sent back through the dispatcher. The messages of a conversation are answered one at a time, under a lease, since a
/// session answers one question at a time: a message that finds its conversation busy is put off for a moment, without
/// holding a worker or using up its attempts (D-R1-88).
/// </summary>
internal sealed partial class ChannelMessageJobHandler(
    ChannelsDbContext context,
    ChannelCatalog catalog,
    ChannelDispatcher dispatcher,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<ChannelMessageJobHandler> logger) : IJobHandler<ChannelMessageJob>
{
    // The run event of a piece of an agent's answer (the AI runtime's content.delta).
    private const string ContentDelta = "content.delta";

    // How long the lease of a conversation lasts unless it is renewed, which it is while its message is answered.
    private static readonly TimeSpan _lease = TimeSpan.FromMinutes(1);

    // How soon a message looks again whether its busy conversation is free, and how long after it came it is given up.
    private static readonly TimeSpan _again = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _patience = TimeSpan.FromHours(1);

    /// <summary>The name of the lease under which a conversation's messages are answered.</summary>
    public static string LeaseOf(Guid channel, string conversation) => $"channels.conversation:{channel:N}:{ContentHash.OfString(conversation)}";

    public async Task<JobOutcome> HandleAsync(ChannelMessageJob job, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await context.Channels.AsNoTracking().FirstOrDefaultAsync(channel => channel.Id == job.Channel, cancellationToken).ConfigureAwait(false) is not { Enabled: true } channel)
        {
            return JobOutcome.Completed;
        }

        if (catalog.Find(channel.PluginId) is not { } plugin)
        {
            return JobOutcome.Fail($"The channel plugin {channel.PluginId} is not enabled.");
        }

        if (await services.GetRequiredService<ILeaseProvider>().TryAcquireAsync(LeaseOf(channel.Id, job.Message.ConversationKey), _lease, cancellationToken).ConfigureAwait(false) is not { } lease)
        {
            return await PostponeAsync(job, cancellationToken).ConfigureAwait(false);
        }

        using var answering = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var kept = KeepAsync(lease, answering.Token);
        try
        {
            return await AnswerAsync(channel, plugin, job, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await answering.CancelAsync().ConfigureAwait(false);
            await kept.ConfigureAwait(false);
            await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<JobOutcome> AnswerAsync(Channel channel, IChatChannel plugin, ChannelMessageJob job, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var conversation = await context.Conversations.FirstOrDefaultAsync(candidate => candidate.ChannelId == channel.Id && candidate.ConversationKey == job.Message.ConversationKey, cancellationToken).ConfigureAwait(false);
        if (conversation is null)
        {
            conversation = new ChannelConversation { Id = IdFactory.System.NewGuid(), WorkspaceId = channel.WorkspaceId, ChannelId = channel.Id, ConversationKey = job.Message.ConversationKey, CreatedAt = now, LastMessageAt = now };
            context.Conversations.Add(conversation);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        string answer;
        using (WorkspaceScope.Begin(channel.WorkspaceId, channel.OwnerId, WorkspaceRole.Admin))
        {
            var answered = await AnswerAsync(channel, conversation, job.Message, cancellationToken).ConfigureAwait(false);
            if (answered.IsFailure && answered.Error.Code == CompletionErrors.InProgress)
            {
                // The channel's owner is asking something in the same conversation, in the web client.
                return await PostponeAsync(job, cancellationToken).ConfigureAwait(false);
            }

            if (answered.IsFailure)
            {
                LogFailed(logger, channel.Id, answered.Error.Message);
                answer = "Sorry, I could not answer that.";
            }
            else
            {
                answer = answered.Value;
            }
        }

        conversation.LastMessageAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await dispatcher.SendAsync(plugin, ChannelService.Config(channel), job.Message.ConversationKey, answer, job.Message.MessageId, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    private async Task<JobOutcome> PostponeAsync(ChannelMessageJob job, CancellationToken cancellationToken)
    {
        if (clock.GetUtcNow() - job.Message.ReceivedAt > _patience)
        {
            return JobOutcome.Fail($"The conversation was busy for more than {_patience}.");
        }

        job.Postpone(services.GetRequiredService<IJobScheduler>(), context, _again);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    // Renews the lease until the message is answered, however long the answer takes.
    private async Task KeepAsync(ILease lease, CancellationToken answered)
    {
        try
        {
            do
            {
                await Task.Delay(_lease / 3, clock, answered).ConfigureAwait(false);
            }
            while (await lease.RenewAsync(_lease, answered).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // The message is answered.
        }
    }

    // The answer of the channel's assistant or agent, in the conversation's session.
    private async Task<Result<string>> AnswerAsync(Channel channel, ChannelConversation conversation, InboundMessage message, CancellationToken cancellationToken)
    {
        if (channel.TargetKind == ChannelTargets.Assistant)
        {
            if (!AssistantId.TryParse(channel.TargetId, out var assistant))
            {
                return Error.Validation(ChannelErrors.Invalid, "The channel's assistant is not an assistant id.");
            }

            var completions = services.GetRequiredService<IAssistantCompletionService>();
            var request = new CompletionRequest(message.Text) { Conversation = conversation.SessionId is { } session ? ConversationId.FromGuid(session) : null, Stream = false };
            var started = await completions.StartAsync(channel.WorkspaceId, assistant, request, cancellationToken).ConfigureAwait(false);
            if (started.IsFailure)
            {
                return started.Error;
            }

            conversation.SessionId = started.Value.Conversation.Value;
            var finished = await started.Value.Finished.ConfigureAwait(false);
            return finished.IsFailure ? finished.Error : finished.Value.Answer.Content;
        }

        if (!AgentId.TryParse(channel.TargetId, out var agent))
        {
            return Error.Validation(ChannelErrors.Invalid, "The channel's agent is not an agent id.");
        }

        var agents = services.GetRequiredService<IAgentCompletions>();
        var run = await agents.StartAsync(agent, message.Text, conversation.SessionId, cancellationToken).ConfigureAwait(false);
        if (run.IsFailure)
        {
            return run.Error;
        }

        conversation.SessionId = run.Value.Session;
        var text = new StringBuilder();
        await foreach (var runEvent in run.Value.Events.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (runEvent.Type == ContentDelta && runEvent.Data.TryGetProperty("text", out var delta))
            {
                text.Append(delta.GetString());
            }
            else if (runEvent.Type is "run.failed" or "run.cancelled" or "run.expired")
            {
                return Error.DependencyFailed(ChannelErrors.Invalid, "The agent's run did not finish.");
            }
        }

        await agents.RecordAsync(run.Value.Run, cancellationToken).ConfigureAwait(false);
        return text.ToString();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Channel {Channel} could not answer a message: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid channel, string reason);
}

/// <summary>How the dispatcher sends, under <c>Prism:Rag:Channels:Dispatch</c>.</summary>
internal sealed class ChannelDispatchOptions
{
    public const string Section = "Prism:Rag:Channels:Dispatch";

    /// <summary>The shortest time between two messages of one channel.</summary>
    public TimeSpan MinimumInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How many times a message is tried.</summary>
    public int Attempts { get; set; } = 4;

    /// <summary>The wait after the first failed attempt; it doubles with each.</summary>
    public TimeSpan Backoff { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// The answers sent to a platform (FR-CH-006): split at the platform's limit, at a paragraph, a line, a sentence or a
/// word, in order; Markdown made plain for a platform that does not show it; one message at a time per channel, at
/// most one per interval; and a message the platform limits or cannot take now tried again after the wait it asked for,
/// or with a growing backoff.
/// </summary>
internal sealed partial class ChannelDispatcher(IOptions<ChannelDispatchOptions> options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (SemaphoreSlim Gate, DateTimeOffset Last)> _channels = new(StringComparer.Ordinal);

    public async Task SendAsync(IChatChannel plugin, ChannelConfig config, string conversation, string text, string? replyTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(config);
        var settings = options.Value;
        var body = plugin.Descriptor.SupportsMarkdown ? text : Plain(text);
        var gate = _channels.GetOrAdd(config.ChannelId, _ => (new SemaphoreSlim(1, 1), DateTimeOffset.MinValue)).Gate;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var first = true;
            foreach (var part in Split(body, plugin.Descriptor.MaximumMessageLength))
            {
                var wait = _channels[config.ChannelId].Last + settings.MinimumInterval - clock.GetUtcNow();
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, clock, cancellationToken).ConfigureAwait(false);
                }

                await SendPartAsync(plugin, config, new OutboundMessage(conversation, part) { ReplyToMessageId = first ? replyTo : null }, settings, cancellationToken).ConfigureAwait(false);
                _channels[config.ChannelId] = (gate, clock.GetUtcNow());
                first = false;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Text split into parts of at most the length given, at the last paragraph, line, sentence or word that fits.</summary>
    public static IReadOnlyList<string> Split(string text, int maximum)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, 1);
        var parts = new List<string>();
        var rest = text.Trim();
        while (rest.Length > maximum)
        {
            var window = rest[..maximum];
            var cut = Cut(window, "\n\n") ?? Cut(window, "\n") ?? CutSentence(window) ?? Cut(window, " ") ?? maximum;
            parts.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            parts.Add(rest);
        }

        return parts;
    }

    /// <summary>Markdown made plain: emphasis, code marks, headings and link syntax removed, the link's address kept.</summary>
    public static string Plain(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var text = LinkPattern().Replace(markdown, "$1 ($2)");
        text = HeadingPattern().Replace(text, string.Empty);
        text = EmphasisPattern().Replace(text, "$2");
        return text.Replace("`", string.Empty, StringComparison.Ordinal);
    }

    private static int? Cut(string window, string separator)
    {
        var at = window.LastIndexOf(separator, StringComparison.Ordinal);
        return at > window.Length / 2 ? at + separator.Length : null;
    }

    private static int? CutSentence(string window)
    {
        var at = Math.Max(window.LastIndexOf(". ", StringComparison.Ordinal), Math.Max(window.LastIndexOf("! ", StringComparison.Ordinal), window.LastIndexOf("? ", StringComparison.Ordinal)));
        return at > window.Length / 2 ? at + 2 : null;
    }

    private async Task SendPartAsync(IChatChannel plugin, ChannelConfig config, OutboundMessage message, ChannelDispatchOptions settings, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await plugin.SendAsync(config, message, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (TransientPortException failure) when (attempt < settings.Attempts)
            {
                var wait = failure is ThrottledPortException { RetryAfter: { } asked } ? asked : settings.Backoff * Math.Pow(2, attempt - 1);
                await Task.Delay(wait, clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^#{1,6}\s+", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"(\*\*|__|\*|_)(\S(?:.*?\S)?)\1")]
    private static partial Regex EmphasisPattern();
}

/// <summary>How the runtime keeps connections, under <c>Prism:Rag:Channels:Runtime</c>.</summary>
internal sealed class ChannelRuntimeOptions
{
    public const string Section = "Prism:Rag:Channels:Runtime";

    /// <summary>How often the enabled channels are reconciled with the connections held.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a connection's lease lasts; it is renewed at each look.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The wait after the first failed connection; it doubles with each, to the maximum.</summary>
    public TimeSpan Backoff { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest wait between two attempts to connect.</summary>
    public TimeSpan MaximumBackoff { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// The connections of the long-lived channels (FR-CH-007; role <c>channels</c>): each look reconciles the enabled
/// channels with the connections this host holds. A channel is connected under a lease, so that one host holds it; a
/// connection that drops, or cannot be made, is made again after a backoff that grows; a disabled or deleted channel's
/// connection is closed. The channel's runtime status says where it stands.
/// </summary>
internal sealed partial class ChannelRuntimeService(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    SystemScope system,
    IOptions<ChannelRuntimeOptions> options,
    TimeProvider clock,
    ILogger<ChannelRuntimeService> logger,
    RoleGate? gate = null) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Held> _held = new();
    private readonly ConcurrentDictionary<Guid, (int Failures, DateTimeOffset Next)> _backoff = new();

    /// <summary>The channels this host holds a connection of now.</summary>
    public IReadOnlyCollection<Guid> Connected => [.. _held.Keys];

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in _held.Keys)
        {
            await CloseAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>One look: connects what should be connected and closes what should not.</summary>
    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        List<(Guid Id, WorkspaceId Workspace, string Plugin, string GroupMode)> wanted;
        using (system.Begin("The channel runtime keeps the connections of every workspace's channels."))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ChannelsDbContext>();
            var catalog = scope.ServiceProvider.GetRequiredService<ChannelCatalog>();
            wanted = [.. (await context.Channels.AcrossWorkspaces().AsNoTracking().Where(channel => channel.Enabled).Select(channel => new { channel.Id, channel.WorkspaceId, channel.PluginId, channel.GroupMode }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Where(channel => catalog.Find(channel.PluginId)?.Descriptor.Transport == ChannelTransport.LongLived)
                .Select(channel => (channel.Id, channel.WorkspaceId, channel.PluginId, channel.GroupMode))];
        }

        foreach (var id in _held.Keys.Where(id => wanted.All(channel => channel.Id != id)).ToList())
        {
            await CloseAsync(id, cancellationToken).ConfigureAwait(false);
        }

        foreach (var channel in wanted)
        {
            if (_held.TryGetValue(channel.Id, out var held))
            {
                if (held.Connection is IChannelConnection { Completion.IsCompleted: true } ended)
                {
                    await DroppedAsync(channel.Id, channel.Workspace, ended.Completion.Exception?.GetBaseException().Message ?? "The connection ended.", cancellationToken).ConfigureAwait(false);
                }
                else if (!await held.Lease.RenewAsync(options.Value.Lease, cancellationToken).ConfigureAwait(false))
                {
                    await CloseAsync(channel.Id, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (_backoff.TryGetValue(channel.Id, out var waiting) && waiting.Next > clock.GetUtcNow())
            {
                continue;
            }

            await ConnectAsync(channel.Id, channel.Workspace, channel.Plugin, channel.GroupMode, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate is not null && !gate.IsEnabled(HostRoles.Channels))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConnectAsync(Guid id, WorkspaceId workspace, string pluginId, string groupMode, CancellationToken cancellationToken)
    {
        // Resolved when first needed, so that a host without a lease provider is refused by the plugin validator.
        var lease = await services.GetRequiredService<ILeaseProvider>().TryAcquireAsync($"channels.connection:{id:N}", options.Value.Lease, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            // Another host holds the connection.
            return;
        }

        try
        {
            ChannelConfig config;
            IChatChannel plugin;
            using (WorkspaceScope.Begin(workspace))
            {
                await using var scope = scopes.CreateAsyncScope();
                var channel = await scope.ServiceProvider.GetRequiredService<ChannelsDbContext>().Channels.AsNoTracking().FirstAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
                config = ChannelService.Config(channel);
                plugin = scope.ServiceProvider.GetRequiredService<ChannelCatalog>().Find(pluginId)!;
            }

            var connection = await plugin.ConnectAsync(config, new ChannelInbox(scopes, id, workspace, groupMode), cancellationToken).ConfigureAwait(false);
            _held[id] = new Held(connection, lease);
            _backoff.TryRemove(id, out _);
            await RecordAsync(id, workspace, new ChannelRuntime(RuntimeStates.Connected, clock.GetUtcNow(), ConnectedAt: clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
            await FailedAsync(id, workspace, failure.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DroppedAsync(Guid id, WorkspaceId workspace, string reason, CancellationToken cancellationToken)
    {
        await CloseAsync(id, cancellationToken).ConfigureAwait(false);
        await FailedAsync(id, workspace, reason, cancellationToken).ConfigureAwait(false);
    }

    // A failed or dropped connection waits a backoff that doubles with each failure in a row.
    private async Task FailedAsync(Guid id, WorkspaceId workspace, string reason, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var failures = (_backoff.TryGetValue(id, out var known) ? known.Failures : 0) + 1;
        var wait = settings.Backoff * Math.Pow(2, Math.Min(failures - 1, 16));
        var next = clock.GetUtcNow() + (wait < settings.MaximumBackoff ? wait : settings.MaximumBackoff);
        _backoff[id] = (failures, next);
        LogConnectionFailed(logger, id, reason);
        await RecordAsync(id, workspace, new ChannelRuntime(RuntimeStates.Reconnecting, clock.GetUtcNow(), reason, NextAttemptAt: next), cancellationToken).ConfigureAwait(false);
    }

    private async Task CloseAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_held.TryRemove(id, out var held))
        {
            try
            {
                await held.Connection.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await held.Lease.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RecordAsync(Guid id, WorkspaceId workspace, ChannelRuntime runtime, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ChannelsDbContext>();
            if (await context.Channels.FirstOrDefaultAsync(channel => channel.Id == id, cancellationToken).ConfigureAwait(false) is { } channel)
            {
                channel.Record(runtime);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A look at the channels' connections failed; the next one tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The connection of channel {Channel} failed or dropped: {Reason}")]
    private static partial void LogConnectionFailed(ILogger logger, Guid channel, string reason);

    private sealed record Held(IAsyncDisposable Connection, ILease Lease);
}
