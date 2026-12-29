using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Prism.Studio.Apps;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Operate.Inbox;

/// <summary>An event of the inbox's stream (L09, section 5): <c>inbox.added</c> or <c>inbox.removed</c>.</summary>
/// <param name="Type">The event's type.</param>
/// <param name="Data">What it names: the item, its kind and its run.</param>
public sealed record InboxEvent(string Type, object Data);

/// <summary>The inbox's events, by workspace, to the streams open on this host (T11.2), as the draft events are.</summary>
public sealed class InboxEvents
{
    private readonly ConcurrentDictionary<WorkspaceId, ConcurrentDictionary<Guid, Channel<InboxEvent>>> _streams = new();

    /// <summary>Opens a stream of a workspace's events; dispose the subscription to close it.</summary>
    public (ChannelReader<InboxEvent> Reader, IDisposable Subscription) Subscribe(WorkspaceId workspace)
    {
        var channel = Channel.CreateBounded<InboxEvent>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
        var id = Guid.NewGuid();
        _streams.GetOrAdd(workspace, _ => new ConcurrentDictionary<Guid, Channel<InboxEvent>>())[id] = channel;
        return (channel.Reader, new Unsubscribe(() =>
        {
            if (_streams.TryGetValue(workspace, out var streams))
            {
                streams.TryRemove(id, out _);
            }

            channel.Writer.TryComplete();
        }));
    }

    /// <summary>Tells every stream of a workspace.</summary>
    public void Publish(WorkspaceId workspace, InboxEvent item)
    {
        if (_streams.TryGetValue(workspace, out var streams))
        {
            foreach (var channel in streams.Values)
            {
                channel.Writer.TryWrite(item);
            }
        }
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

/// <summary>What the followers tell the inbox, made into its stream's events and its notifications (T11.2): a row for each person an arriving item
/// is for, and an email through the job <c>mail</c> for each who allows it; the rows are done when the item no longer waits.</summary>
public sealed class InboxSignals(InboxEvents events, TimeProvider time, INotificationStore? store = null, IInboxRecipients? recipients = null,
    IJobQueue? jobs = null) : IInboxSignals
{
    /// <inheritdoc />
    public async ValueTask AddedAsync(InboxArrival item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        events.Publish(item.Workspace, new InboxEvent("inbox.added", new { id = item.Id, kind = item.Kind, runId = item.Run.Value }));
        if (store is null || recipients is null)
        {
            return;
        }

        var people = await recipients.ResolveAsync(item.Workspace, item.Assignees, item.Kind == "question" ? "runs.answer" : "approvals.decide", ct);
        var told = await store.AddAsync(item.Workspace, item, Title(item), people, time.GetUtcNow(), ct);
        if (jobs is null)
        {
            return;
        }

        using var scope = WorkspaceScope.Begin(item.Workspace);
        foreach (var person in told)
        {
            if (await store.EmailAllowedAsync(item.Workspace, person, ct))
            {
                await jobs.EnqueueAsync(new JobRequest(InboxMailWorker.Queue, InboxMailWorker.Kind,
                    JsonSerializer.SerializeToElement(new { user = person, item = item.Id, title = Title(item) }))
                {
                    FairKey = item.Workspace.Value,
                }, ct);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask RemovedAsync(WorkspaceId workspace, RunId run, string? id, CancellationToken ct)
    {
        events.Publish(workspace, new InboxEvent("inbox.removed", new { id, runId = run.Value }));
        if (store is not null)
        {
            await store.DoneAsync(workspace, run, id, time.GetUtcNow(), ct);
        }
    }

    /// <summary>The title of an item's notification: what kind of thing waits and the tool or node it is for, never what the request holds.</summary>
    public static string Title(InboxArrival item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var what = item.Kind switch
        {
            "question" => "A question",
            "stepApproval" => "An approval step",
            _ => "A tool approval",
        };
        var title = item.Title is { Length: > 0 } named ? $"{what}: {named}" : what;
        return title.Length <= 200 ? title : title[..200];
    }
}
