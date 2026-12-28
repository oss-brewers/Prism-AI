using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Apps.Following;

/// <summary>A run to follow: its workspace, its app and its session.</summary>
public sealed record FollowedRun(WorkspaceId Workspace, RunId Run, Guid App, Guid? Session);

/// <summary>Asks for a run to be followed.</summary>
public interface IRunFollowing
{
    /// <summary>Puts a run on the follow queue, where one follower takes it.</summary>
    ValueTask EnqueueAsync(FollowedRun run, CancellationToken ct);
}

/// <summary>The follow queue on the job queue: a job's lease is the run's one follower (L07, section 5), renewed while it follows, and taken by
/// another instance when it lapses.</summary>
public sealed class RunFollowQueue(IJobQueue jobs) : IRunFollowing
{
    /// <summary>The queue.</summary>
    public const string Queue = "apps.follow";

    /// <summary>The kind of its jobs.</summary>
    public const string Kind = "run.follow";

    /// <inheritdoc />
    public async ValueTask EnqueueAsync(FollowedRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        using var scope = WorkspaceScope.Begin(run.Workspace);
        await jobs.EnqueueAsync(new JobRequest(Queue, Kind, JsonSerializer.SerializeToElement(new { run = run.Run.Value, app = run.App, session = run.Session }))
        {
            FairKey = run.Workspace.Value,
        }, ct);
    }

    /// <summary>The run a leased job follows.</summary>
    public static FollowedRun Read(LeasedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var p = job.Payload;
        return new FollowedRun(new WorkspaceId(job.Workspace!), new RunId(p.GetProperty("run").GetString()!), p.GetProperty("app").GetGuid(),
            p.TryGetProperty("session", out var s) && s.ValueKind == JsonValueKind.String ? s.GetGuid() : null);
    }
}

/// <summary>How following a run ended.</summary>
public enum FollowOutcome
{
    /// <summary>The run ended and its turn is written.</summary>
    Ended,

    /// <summary>The component's stream closed before the run ended: follow again later.</summary>
    Unfinished,
}

/// <summary>Writes the end of a turn from a run's Studio events (L07, section 5): the assistant's message, a notice for a question, an approval or a
/// failure, the session released and the link's final status and cost. Each row has an identifier made from the run and the event, so that a
/// follower that is replaced writes each once.</summary>
public sealed class RunTurnWriter(ISessionStore sessions, IRunLinkStore links, TimeProvider time, Chat.IAfterTurn? afterTurn = null,
    IEnumerable<IRunSignals>? signals = null, IEnumerable<IInboxSignals>? inbox = null, Stores.IRunChildren? children = null)
{
    private readonly IReadOnlyList<IRunSignals> _signals = [.. signals ?? []];
    private readonly IReadOnlyList<IInboxSignals> _inbox = [.. inbox ?? []];

    /// <summary>Writes what one event asks; true when the run has ended.</summary>
    public async ValueTask<bool> ApplyAsync(FollowedRun run, StudioEvent item, TurnState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(state);
        switch (item.Type)
        {
            case "usage":
                state.Cost = item.Data.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDecimal() : null;
                state.Usage = item.Data.Clone();
                return false;
            case "citations":
                state.Citations = item.Data.Clone();
                return false;
            case "agent.delegated" when children is not null && Text(item.Data, "childRunId") is { Length: > 0 } child:
                // A team's member or a flow's agent node: its usage is counted under this run's app and design (T11.3).
                await children.RecordAsync(run.Workspace, run.Run, child, ct);
                return false;
            case "input.requested":
                await NoticeAsync(run, item, Text(item.Data, "question") ?? "The agent asks a question.", ct);
                await ArrivedAsync(run, item, ct);
                return false;
            case "approval.requested":
                await NoticeAsync(run, item, $"Waiting for approval{(Text(item.Data, "tool") is { } tool ? " of " + tool : string.Empty)}.", ct);
                foreach (var signal in _signals)
                {
                    await signal.ApprovalWaitingAsync(run, item, ct);
                }

                await ArrivedAsync(run, item, ct);
                return false;
            case "approval.decided" or "input.received" when Text(item.Data, "requestId") is { } answered && _inbox.Count > 0:
                var queue = (await links.GetAsync(run.Workspace, run.Run, ct))?.Component == RunComponent.Workflow ? InboxIds.Workflow : InboxIds.Agents;
                foreach (var signal in _inbox)
                {
                    await signal.RemovedAsync(run.Workspace, run.Run, InboxIds.For(queue, run.Run, answered), ct);
                }

                return false;
            case WorkflowEventProjector.VariablesEvent when run.Session is { } holder && item.Data.TryGetProperty("variables", out var variables):
                // A flow's conversation variables go back to the session when the run parks for input or ends (T7.6), on top of those it had.
                await sessions.SetVariablesAsync(run.Workspace, holder, Merge(await sessions.GetAsync(run.Workspace, holder, ct), variables), ct);
                return false;
            case "message.completed" when Text(item.Data, "text") is { Length: > 0 } text && run.Session is { } session:
                // The answer's row (L07, section 3): its text without markers, its citations, the files it gave and the run's usage.
                state.Answer = IdOf(run, item.Id);
                await sessions.AppendOnceAsync(run.Workspace, new Message(state.Answer.Value, session, "assistant", text)
                {
                    Run = run.Run,
                    Citations = item.Data.TryGetProperty("citations", out var citations) && citations.ValueKind is JsonValueKind.Array or JsonValueKind.Object
                        ? citations.Clone()
                        : state.Citations,
                    Attachments = Files(item.Data),
                    Usage = state.Usage,
                }, ct);
                return false;
            case "run.completed" or "run.failed" or "run.cancelled":
                if (item.Type != "run.completed")
                {
                    await NoticeAsync(run, item, $"The run {(item.Type == "run.failed" ? "failed" : "was cancelled")}: {Text(item.Data, "code")}.", ct);
                }

                await EndAsync(run, item.Type["run.".Length..], state.Cost, ct);
                foreach (var signal in _signals)
                {
                    await signal.RunEndedAsync(run, item.Type["run.".Length..], item, ct);
                }

                foreach (var signal in _inbox)
                {
                    await signal.RemovedAsync(run.Workspace, run.Run, null, ct);
                }

                if (item.Type == "run.completed" && run.Session is { } ended && afterTurn is not null)
                {
                    // The title after the first turn and the follow-up questions are the background lane's (T9.1).
                    await afterTurn.TurnEndedAsync(new Chat.EndedTurn(run.Workspace, run.App, ended, run.Run, state.Answer), ct);
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Ends a run's record: its final status and cost, and its session released.</summary>
    public async ValueTask EndAsync(FollowedRun run, string status, decimal? cost, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        await links.FinishAsync(run.Workspace, run.Run, status, time.GetUtcNow(), cost, ct);
        if (run.Session is { } session)
        {
            await sessions.ReleaseAsync(run.Workspace, session, run.Run, ct);
        }
    }

    // What waits for a person in a followed run, told to the inbox (T11.2): its identifier by the component that runs it, the people it names and
    // a title without its content.
    private async ValueTask ArrivedAsync(FollowedRun run, StudioEvent item, CancellationToken ct)
    {
        if (_inbox.Count == 0 || Text(item.Data, "requestId") is not { } request)
        {
            return;
        }

        var workflow = (await links.GetAsync(run.Workspace, run.Run, ct))?.Component == RunComponent.Workflow;
        var arrival = new InboxArrival(run.Workspace, InboxIds.For(workflow ? InboxIds.Workflow : InboxIds.Agents, run.Run, request),
            item.Type == "input.requested" ? "question" : workflow ? "stepApproval" : "toolApproval", run.Run)
        {
            Assignees = item.Data.TryGetProperty("assignees", out var named) && named.ValueKind == JsonValueKind.Array
                ? [.. named.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!)]
                : [],
            Title = Text(item.Data, "tool") ?? Text(item.Data, "nodeId"),
        };
        foreach (var signal in _inbox)
        {
            await signal.AddedAsync(arrival, ct);
        }
    }

    private async ValueTask NoticeAsync(FollowedRun run, StudioEvent item, string text, CancellationToken ct)
    {
        if (run.Session is { } session)
        {
            await sessions.AppendOnceAsync(run.Workspace, new Message(IdOf(run, item.Id), session, "notice", text) { Run = run.Run }, ct);
        }
    }

    /// <summary>A row's identifier, the same for every follower of the run.</summary>
    public static Guid IdOf(FollowedRun run, string eventId)
    {
        ArgumentNullException.ThrowIfNull(run);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{run.Workspace.Value}/{run.Run.Value}/{eventId}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    // The session's variables with a run's on top.
    private static JsonElement Merge(Session? session, JsonElement variables)
    {
        var merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (session?.Variables is { ValueKind: JsonValueKind.Object } earlier)
        {
            foreach (var variable in earlier.EnumerateObject())
            {
                merged[variable.Name] = variable.Value;
            }
        }

        foreach (var variable in variables.EnumerateObject())
        {
            merged[variable.Name] = variable.Value;
        }

        return JsonSerializer.SerializeToElement(merged);
    }

    // The files an answer gave, as message.completed names them.
    private static IReadOnlyList<MessageAttachment> Files(JsonElement data)
    {
        if (!data.TryGetProperty("attachments", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Select(a => new MessageAttachment(
            Text(a, "id") ?? Text(a, "link") ?? Text(a, "name") ?? string.Empty, Text(a, "name") ?? "file", Text(a, "mediaType") ?? "application/octet-stream",
            a.TryGetProperty("sizeBytes", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0))];
    }

    private static string? Text(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>What else hears of a followed run (T9.4): its end and an approval it waits for, after the turn's rows are written. A signal may be heard
/// again when a follower is replaced, so it acts once by the run's identifier or harmlessly twice.</summary>
public interface IRunSignals
{
    /// <summary>The run ended: <c>completed</c>, <c>failed</c> or <c>cancelled</c>, with the event that ended it.</summary>
    ValueTask RunEndedAsync(FollowedRun run, string status, StudioEvent end, CancellationToken ct);

    /// <summary>The run waits for an approval.</summary>
    ValueTask ApprovalWaitingAsync(FollowedRun run, StudioEvent request, CancellationToken ct);
}

/// <summary>What a follower accumulates across a turn.</summary>
public sealed class TurnState
{
    /// <summary>The run's cost, from its usage.</summary>
    public decimal? Cost { get; set; }

    /// <summary>The run's usage, as its <c>usage</c> event gave it.</summary>
    public JsonElement? Usage { get; set; }

    /// <summary>The run's citations, as its <c>citations</c> event gave them.</summary>
    public JsonElement? Citations { get; set; }

    /// <summary>The answer's message, once written.</summary>
    public Guid? Answer { get; set; }
}

/// <summary>Follows one run: projects its events with content, and writes its turn.</summary>
public sealed class RunFollower(IAppStore apps, RunComponents components, RunTurnWriter writer)
{
    /// <summary>Follows a run until it ends, or until the component's stream closes.</summary>
    public async ValueTask<FollowOutcome> FollowAsync(FollowedRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var app = await apps.GetAsync(run.Workspace, run.App, ct);
        var principal = app is null
            ? new Principal(run.Workspace, "system:follower", PrincipalKind.System).WithPermissions(["runs.read", "runs.read_content"])
            : AppRunner.AppPrincipal(app).WithPermissions(["runs.read", "runs.read_content"]);
        var context = new ProjectionContext { IncludeInternal = true };
        var state = new TurnState();
        await foreach (var item in components.ProjectAsync(principal, run.Run, context, ct))
        {
            if (!item.IsTransient && await writer.ApplyAsync(run, item, state, ct))
            {
                return FollowOutcome.Ended;
            }
        }

        return FollowOutcome.Unfinished;
    }
}

/// <summary>The settings of the apps role's background work.</summary>
public sealed class FollowerOptions
{
    /// <summary>How long a follower's lease lasts without renewal.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a lease is renewed.</summary>
    public TimeSpan Renew { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How often the queue is read when it was empty.</summary>
    public TimeSpan Poll { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many runs one instance follows at once.</summary>
    public int Concurrency { get; set; } = 64;

    /// <summary>When a run whose stream closed before it ended is followed again.</summary>
    public TimeSpan Retry { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>The follower service of the apps role: leases follow jobs and follows each run, renewing the lease; a run whose stream closed before it
/// ended goes back on the queue.</summary>
public sealed partial class RunFollowerService(IJobQueue jobs, RunFollower follower, FollowerOptions options, TimeProvider time, ILogger<RunFollowerService> logger) : BackgroundService
{
    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";
    private int _running;

    /// <summary>Leases and follows one batch; the number of runs taken.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var free = options.Concurrency - Volatile.Read(ref _running);
        if (free <= 0)
        {
            return 0;
        }

        var leased = await jobs.LeaseAsync(RunFollowQueue.Queue, _worker, free, options.Lease, ct);
        foreach (var job in leased)
        {
            Interlocked.Increment(ref _running);
            _ = Task.Run(() => FollowJobAsync(job, ct), CancellationToken.None);
        }

        return leased.Count;
    }

    /// <summary>Follows one leased job to its end.</summary>
    public async Task FollowJobAsync(LeasedJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        using var renewing = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewal = RenewAsync(job, renewing.Token);
        var followed = RunFollowQueue.Read(job);

        // The follower's spans and log lines carry the run's workspace and the run (L11, section 5).
        using var telemetry = StudioTelemetry.Begin(followed.Workspace.Value, followed.Run.Value);
        using var logScope = logger.BeginScope(StudioTelemetry.LogScope(followed.Workspace.Value, followed.Run.Value));
        try
        {
            var outcome = await follower.FollowAsync(followed, renewing.Token);
            if (outcome == FollowOutcome.Ended)
            {
                LogFollowed(logger, followed.Run.Value);
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            else
            {
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow() + options.Retry, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopping: the lease lapses and another instance takes the run over.
        }
        catch (Exception exception)
        {
            LogFailed(logger, job.Id, exception.GetType().Name);
            await jobs.FailAsync(job.Id, _worker, time.GetUtcNow() + options.Retry, CancellationToken.None);
        }
        finally
        {
            await renewing.CancelAsync();
            try
            {
                await renewal;
            }
            catch (OperationCanceledException)
            {
            }

            Interlocked.Decrement(ref _running);
        }
    }

    private async Task RenewAsync(LeasedJob job, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(options.Renew, time, ct);
            if (!await jobs.RenewAsync(job.Id, _worker, options.Lease, ct))
            {
                return;
            }
        }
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
                LogPassFailed(logger, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(options.Poll, time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Following the run of job {Job} failed ({Error}); it will be followed again.")]
    private static partial void LogFailed(ILogger logger, Guid job, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "A pass of the follower failed ({Error}).")]
    private static partial void LogPassFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "The run {Run} was followed to its end and its turn written.")]
    private static partial void LogFollowed(ILogger logger, string run);
}
