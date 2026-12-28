using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Apps;
using Prism.Studio.Extensions;

namespace Prism.Studio.Channels;

/// <summary>How answers are sent to the platforms, under <c>Prism:Studio:Channels</c>.</summary>
public sealed class ChannelOptions
{
    /// <summary>The section of the settings.</summary>
    public const string Section = "Prism:Studio:Channels";

    /// <summary>The public address of Studio's web client, which a request's link to the inbox opens; without it the link is a path.</summary>
    public Uri? PublicBaseUrl { get; set; }

    /// <summary>The shortest time between two edits of an answer being written (L07, section 10: at most once a second).</summary>
    public TimeSpan EditInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The shortest time between two messages of one channel.</summary>
    public TimeSpan MinimumInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How many times a message is tried.</summary>
    public int Attempts { get; set; } = 4;

    /// <summary>The wait after the first failed attempt; it doubles with each.</summary>
    public TimeSpan Backoff { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long one job follows a run before it hands the rest to a job of its own, so that a run that waits for days holds no worker.</summary>
    public TimeSpan FollowSlice { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long after its start a run is followed at most.</summary>
    public TimeSpan FollowLimit { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often the role <c>channels</c> reconciles the enabled channels with the connections it holds.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a connection's lease lasts; it is renewed at each look.</summary>
    public TimeSpan ConnectionLease { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The wait after the first failed connection; it doubles with each, to the maximum.</summary>
    public TimeSpan ConnectionBackoff { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest wait between two attempts to connect.</summary>
    public TimeSpan MaximumConnectionBackoff { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>The conversation an answer goes to, and where a request's inbox item is.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="ConversationKey">The conversation at the platform.</param>
/// <param name="ReplyTo">The platform's identifier of the message the answer answers.</param>
/// <param name="InboxLink">The address of a request's inbox item, by the request's identifier.</param>
public sealed record ReplyTarget(Guid Channel, string ConversationKey, string? ReplyTo, Func<string, Uri?> InboxLink);

/// <summary>How far a run was followed: the identifier of the last event handled, and whether the run ended.</summary>
/// <param name="LastEventId">The last event with an identifier; null when none came.</param>
/// <param name="Ended">Whether the run completed, failed or was cancelled.</param>
public sealed record ReplyProgress(string? LastEventId, bool Ended);

/// <summary>
/// A run's events made into a platform's messages (L07, section 10): while the answer is written, one message edited at most once a second where
/// the platform can edit, and nothing where it cannot; the final text split at the platform's limit, at a paragraph, a line, a sentence or a word,
/// with its citations as a numbered list of links; Markdown made plain for a platform that does not show it; a question or an approval as the
/// platform's buttons where it has them, and always a link to the inbox; a failure as a short apology with its code. One message at a time per
/// channel, at most one per interval; a message the platform limits or cannot take now is tried again after the wait it asked for, or with a growing
/// backoff.
/// </summary>
public sealed partial class ChannelReplier(ChannelOptions options, TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, Pace> _paces = new();

    /// <summary>Follows a run's events into the conversation until the run ends or the events stop.</summary>
    public async Task<ReplyProgress> ReplyAsync(IChatChannel platform, ChannelConfig config, ReplyTarget target, IAsyncEnumerable<StudioEvent> events, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(events);
        var descriptor = platform.Descriptor;
        var partial = new StringBuilder();
        SentMessage? writing = null;
        var lastEdit = DateTimeOffset.MinValue;
        JsonElement? citations = null;
        string? lastId = null;
        try
        {
            await foreach (var item in events.WithCancellation(ct))
            {
                if (!item.IsTransient)
                {
                    lastId = item.Id;
                }

                switch (item.Type)
                {
                    case "content.delta" or "message.snapshot":
                        if (item.Type == "message.snapshot")
                        {
                            partial.Clear();
                        }

                        partial.Append(Text(item.Data, "text"));
                        if (descriptor.SupportsMessageEdit && partial.ToString().Trim() is { Length: > 0 } sofar && time.GetUtcNow() - lastEdit >= options.EditInterval)
                        {
                            var shown = new OutboundMessage(target.ConversationKey, Shape(descriptor, sofar, writing: true)) { ReplyToMessageId = target.ReplyTo };
                            if (writing is null)
                            {
                                writing = await SendAsync(platform, config, target.Channel, shown, ct);
                            }
                            else
                            {
                                await EditAsync(platform, config, target.Channel, writing, shown, ct);
                            }

                            lastEdit = time.GetUtcNow();
                        }

                        break;
                    case "citations":
                        citations = item.Data.Clone();
                        break;
                    case "message.completed":
                        var final = Text(item.Data, "text") ?? partial.ToString();
                        if (item.Data.ValueKind == JsonValueKind.Object && item.Data.TryGetProperty("citations", out var given) && given.ValueKind == JsonValueKind.Object)
                        {
                            citations = given.Clone();
                        }

                        if (final.Length > 0)
                        {
                            await FinishAsync(platform, config, target, writing, Compose(final, citations), ct);
                        }

                        writing = null;
                        partial.Clear();
                        citations = null;
                        break;
                    case "input.requested":
                        await RequestAsync(platform, config, target, item,
                            $"{Text(item.Data, "question") ?? "The app asks a question."}\n\nReply here to answer, or answer in the inbox.", ct);
                        break;
                    case "approval.requested":
                        await RequestAsync(platform, config, target, item,
                            $"Waiting for approval{(Text(item.Data, "tool") is { } tool ? " of " + tool : string.Empty)}. Someone with the right to decide it does so in the inbox.", ct);
                        break;
                    case "run.failed" or "run.cancelled":
                        await SendAsync(platform, config, target.Channel, new OutboundMessage(target.ConversationKey,
                            $"Sorry, I could not answer that ({Text(item.Data, "code") ?? item.Type}).")
                        { ReplyToMessageId = target.ReplyTo }, ct);
                        return new ReplyProgress(lastId, Ended: true);
                    case "run.completed":
                        return new ReplyProgress(lastId, Ended: true);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The events' own time ran out: the rest is followed later.
        }

        return new ReplyProgress(lastId, Ended: false);
    }

    /// <summary>A short apology for a message that could not start a run, with the code of why.</summary>
    public Task<SentMessage> ApologiseAsync(IChatChannel platform, ChannelConfig config, Guid channel, string conversation, string? replyTo, string code, CancellationToken ct) =>
        SendAsync(platform, config, channel, new OutboundMessage(conversation, $"Sorry, I could not answer that ({code}).") { ReplyToMessageId = replyTo }, ct);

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

    /// <summary>An answer with its citations after it, as a numbered list of the sources and their links (L09, section 4).</summary>
    public static string Compose(string text, JsonElement? citations)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (citations is not { ValueKind: JsonValueKind.Object } given || !given.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
        {
            return text;
        }

        var lines = new List<string>();
        var number = 0;
        foreach (var source in sources.EnumerateArray())
        {
            number++;
            var name = Text(source, "documentName") ?? Text(source, "title") ?? $"Source {number}";
            var link = Text(source, "sourceUrl") ?? Text(source, "link");
            lines.Add(link is null ? $"[{number}] {name}" : $"[{number}] [{name}]({link})");
        }

        return lines.Count == 0 ? text : $"{text}\n\nSources:\n{string.Join('\n', lines)}";
    }

    // An answer as the platform shows it: plain where it has no Markdown, and, while it is written, cut to the platform's limit.
    private static string Shape(ChannelDescriptor descriptor, string text, bool writing = false)
    {
        var shaped = descriptor.SupportsMarkdown ? text : Plain(text);
        return writing && shaped.Length > descriptor.MaximumMessageLength ? shaped[..(descriptor.MaximumMessageLength - 1)] + "…" : shaped;
    }

    // The final answer: the message being written edited to its first part, or sent; the rest sent after it.
    private async Task FinishAsync(IChatChannel platform, ChannelConfig config, ReplyTarget target, SentMessage? writing, string text, CancellationToken ct)
    {
        var parts = Split(Shape(platform.Descriptor, text), platform.Descriptor.MaximumMessageLength);
        for (var index = 0; index < parts.Count; index++)
        {
            var message = new OutboundMessage(target.ConversationKey, parts[index]) { ReplyToMessageId = index == 0 ? target.ReplyTo : null };
            if (index == 0 && writing is not null)
            {
                await EditAsync(platform, config, target.Channel, writing, message, ct);
            }
            else
            {
                await SendAsync(platform, config, target.Channel, message, ct);
            }
        }
    }

    // A question or an approval: the platform's buttons where it has them, and the link to the inbox always.
    private async Task RequestAsync(IChatChannel platform, ChannelConfig config, ReplyTarget target, StudioEvent item, string text, CancellationToken ct)
    {
        var link = Text(item.Data, "requestId") is { } request ? target.InboxLink(request) : null;
        var message = new OutboundMessage(target.ConversationKey, Shape(platform.Descriptor, text)) { ReplyToMessageId = target.ReplyTo };
        if (link is not null)
        {
            message = platform.Descriptor.SupportsButtons
                ? message with { Text = $"{message.Text}\n{link}", Buttons = [new ChannelButton("Open in the inbox", link)] }
                : message with { Text = $"{message.Text}\nOpen in the inbox: {link}" };
        }

        await SendAsync(platform, config, target.Channel, message, ct);
    }

    private Task<SentMessage> SendAsync(IChatChannel platform, ChannelConfig config, Guid channel, OutboundMessage message, CancellationToken ct) =>
        PacedAsync(channel, () => platform.SendAsync(config, message, ct), ct);

    private Task EditAsync(IChatChannel platform, ChannelConfig config, Guid channel, SentMessage sent, OutboundMessage message, CancellationToken ct) =>
        sent.MessageId is null
            ? Task.CompletedTask
            : PacedAsync(channel, async () =>
            {
                await platform.EditAsync(config, sent, message, ct);
                return sent;
            }, ct);

    // One call at a time per channel, at most one per interval, tried again while the platform asks to wait or fails for now.
    private async Task<SentMessage> PacedAsync(Guid channel, Func<Task<SentMessage>> call, CancellationToken ct)
    {
        var pace = _paces.GetOrAdd(channel, _ => new Pace());
        await pace.Gate.WaitAsync(ct);
        try
        {
            var wait = pace.Last + options.MinimumInterval - time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, ct);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await call();
                }
                catch (ChannelFailureException failure) when (failure.IsRetryable && attempt < options.Attempts)
                {
                    await Task.Delay(failure.RetryAfter ?? (options.Backoff * Math.Pow(2, attempt - 1)), time, ct);
                }
                finally
                {
                    pace.Last = time.GetUtcNow();
                }
            }
        }
        finally
        {
            pace.Gate.Release();
        }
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

    private static string? Text(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^#{1,6}\s+", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"(\*\*|__|\*|_)(\S(?:.*?\S)?)\1")]
    private static partial Regex EmphasisPattern();

    private sealed class Pace
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset Last { get; set; } = DateTimeOffset.MinValue;
    }
}
