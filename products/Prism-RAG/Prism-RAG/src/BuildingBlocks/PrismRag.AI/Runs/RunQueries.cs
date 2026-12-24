using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs;

/// <summary>A run as the modules that start runs show it (table <c>runs</c>).</summary>
/// <param name="Id">The run.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="DefinitionId">The definition it runs.</param>
/// <param name="DefinitionHash">The definition version it runs.</param>
/// <param name="Session">The agent session it belongs to.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Trigger">What started it.</param>
/// <param name="Inputs">Its input.</param>
/// <param name="Outputs">Its outputs, once it succeeded.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="Usage">The model tokens it used.</param>
/// <param name="Steps">The node activations it took.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="StartedAt">When a host began it.</param>
/// <param name="FinishedAt">When it ended.</param>
public sealed record RunSummary(
    RunId Id,
    RunKind Kind,
    string DefinitionId,
    string DefinitionHash,
    Guid? Session,
    RunStatus Status,
    string? Trigger,
    JsonElement Inputs,
    JsonElement? Outputs,
    JsonElement? Error,
    JsonElement? Usage,
    int Steps,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt)
{
    /// <summary>Whether the run has ended.</summary>
    public bool IsFinished => Run.IsTerminal(Status);
}

/// <summary>Which runs of a definition to list, newest first.</summary>
/// <param name="Kind">Their kind.</param>
/// <param name="DefinitionId">Their definition.</param>
public sealed record RunFilter(RunKind Kind, string DefinitionId)
{
    /// <summary>Only runs in this status.</summary>
    public RunStatus? Status { get; init; }

    /// <summary>Only runs of this session.</summary>
    public Guid? Session { get; init; }

    /// <summary>Only runs of these sessions.</summary>
    public IReadOnlyCollection<Guid>? Sessions { get; init; }

    /// <summary>Only runs created at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only runs created before this time.</summary>
    public DateTimeOffset? To { get; init; }
}

/// <summary>
/// One node activation of a run's trace (FR-AGT-041): when it started and ended, the port it chose, summaries of its
/// inputs and outputs (secret values redacted, cut to <see cref="RunTraceBuilder.SummaryLength"/> characters), its
/// model tokens and its failure. A node in a loop has one entry per round.
/// </summary>
/// <param name="NodeId">The node.</param>
/// <param name="Step">The run's step it was.</param>
/// <param name="Status"><c>running</c>, <c>waiting</c>, <c>completed</c> or <c>failed</c>.</param>
/// <param name="StartedAt">When it began.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="DurationMs">How long it ran.</param>
/// <param name="Port">The port it continued on.</param>
/// <param name="Inputs">A summary of its resolved inputs.</param>
/// <param name="Outputs">A summary of its outputs.</param>
/// <param name="Usage">Its model tokens.</param>
/// <param name="Error">Its failure: <c>{ code, message, handled }</c>.</param>
public sealed record RunTraceEntry(
    string NodeId,
    int Step,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    double? DurationMs,
    string? Port,
    string? Inputs,
    string? Outputs,
    JsonElement? Usage,
    JsonElement? Error);

/// <summary>What a run said and left for its session: its answer's text and the conversation variables it set.</summary>
/// <param name="Content">The text of its content events, in order.</param>
/// <param name="Variables">The last value of each conversation variable it set.</param>
public sealed record RunTranscript(string Content, IReadOnlyDictionary<string, JsonElement> Variables);

/// <summary>Reads the runs the run service keeps, for the modules that start them (design document 04, section 6).</summary>
public interface IRunQueries
{
    /// <summary>A run of the current workspace, or null.</summary>
    Task<RunSummary?> GetAsync(RunId run, CancellationToken cancellationToken);

    /// <summary>A page of a definition's runs, newest first, from an offset; one more than the limit tells there is a next page.</summary>
    Task<IReadOnlyList<RunSummary>> ListAsync(RunFilter filter, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>The node activations of a run, in the order they started.</summary>
    Task<IReadOnlyList<RunTraceEntry>> TraceAsync(RunId run, CancellationToken cancellationToken);

    /// <summary>The answer and the conversation variables of a run.</summary>
    Task<RunTranscript> TranscriptAsync(RunId run, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the finished runs of a kind that ended before a time, of every workspace, with their events, requests,
    /// checkpoints and effects; returns their ids. The caller opens a system scope.
    /// </summary>
    Task<IReadOnlyList<RunId>> DeleteFinishedAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the finished runs of a kind of the current workspace that ended before a time, as
    /// <see cref="DeleteFinishedAsync"/> does for every workspace: for a retention a workspace sets (FR-ADM-012).
    /// </summary>
    Task<IReadOnlyList<RunId>> DeleteFinishedOfWorkspaceAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken);

    /// <summary>How many runs of the current workspace are queued or running, child runs not counted (FR-ADM-007).</summary>
    Task<int> CountActiveAsync(CancellationToken cancellationToken);
}

/// <summary>Builds a run's trace from its stored events.</summary>
public static class RunTraceBuilder
{
    /// <summary>The longest summary of a node's inputs or outputs.</summary>
    public const int SummaryLength = 2000;

    private static readonly string _started = typeof(NodeStartedEvent).FullName!;
    private static readonly string _completed = typeof(NodeCompletedEvent).FullName!;
    private static readonly string _failed = typeof(NodeFailedEvent).FullName!;

    /// <summary>A JSON value as the text of a summary: cut at <see cref="SummaryLength"/> characters, with an ellipsis when cut.</summary>
    public static string Summary(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.Undefined ? string.Empty : value.GetRawText();
        return text.Length <= SummaryLength ? text : string.Concat(text.AsSpan(0, SummaryLength), "…");
    }

    /// <summary>The trace of a run's host events, in their order.</summary>
    public static IReadOnlyList<RunTraceEntry> Build(IEnumerable<HostEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var entries = new List<RunTraceEntry>();
        var open = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var hostEvent in events)
        {
            if (hostEvent.Kind == HostEventKinds.Request && Node(hostEvent.Payload.TryGetProperty("portId", out var port) ? port.GetString() : null) is { } waiting && open.TryGetValue(waiting, out var asked))
            {
                entries[asked] = entries[asked] with { Status = "waiting" };
                continue;
            }

            if (hostEvent.Kind != HostEventKinds.Custom || !hostEvent.Payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || Text(data, nameof(NodeStartedEvent.NodeId)) is not { } nodeId)
            {
                continue;
            }

            var type = Text(hostEvent.Payload, "type");
            if (type == _started)
            {
                open[nodeId] = entries.Count;
                var step = data.TryGetProperty(nameof(NodeStartedEvent.Step), out var number) && number.ValueKind == JsonValueKind.Number ? number.GetInt32() : 0;
                entries.Add(new RunTraceEntry(nodeId, step, "running", hostEvent.At, null, null, null, null, null, null, null));
            }
            else if ((type == _completed || type == _failed) && open.TryGetValue(nodeId, out var index))
            {
                var entry = entries[index];
                var duration = Milliseconds(data);
                if (type == _completed)
                {
                    entries[index] = entry with
                    {
                        Status = "completed",
                        FinishedAt = hostEvent.At,
                        DurationMs = duration,
                        Port = Text(data, nameof(NodeCompletedEvent.Port)),
                        Inputs = Text(data, nameof(NodeCompletedEvent.Inputs)),
                        Outputs = Text(data, nameof(NodeCompletedEvent.Outputs)),
                        Usage = data.TryGetProperty(nameof(NodeCompletedEvent.Usage), out var usage) && usage.ValueKind == JsonValueKind.Object ? usage.Clone() : null,
                    };
                    open.Remove(nodeId);
                }
                else
                {
                    var handled = data.TryGetProperty(nameof(NodeFailedEvent.Handled), out var flag) && flag.ValueKind == JsonValueKind.True;
                    entries[index] = entry with
                    {
                        Status = handled ? entry.Status : "failed",
                        FinishedAt = handled ? entry.FinishedAt : hostEvent.At,
                        DurationMs = handled ? entry.DurationMs : duration,
                        Error = JsonSerializer.SerializeToElement(new { code = Text(data, nameof(NodeFailedEvent.Code)), message = Text(data, nameof(NodeFailedEvent.Message)), handled }),
                    };
                    if (!handled)
                    {
                        open.Remove(nodeId);
                    }
                }
            }
        }

        return entries;
    }

    /// <summary>The transcript of a run's host events.</summary>
    public static RunTranscript Transcript(IEnumerable<HostEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var content = new System.Text.StringBuilder();
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var variable = typeof(ConversationVariableSetEvent).FullName!;
        foreach (var hostEvent in events)
        {
            if (hostEvent.Kind == HostEventKinds.Custom && Text(hostEvent.Payload, "type") == variable && hostEvent.Payload.TryGetProperty("data", out var data)
                && Text(data, nameof(ConversationVariableSetEvent.Key)) is { } key && data.TryGetProperty(nameof(ConversationVariableSetEvent.Value), out var value))
            {
                variables[key] = value.Clone();
                continue;
            }

            foreach (var runEvent in RunEventProjector.Project(hostEvent).Where(projected => projected.Type == RunEventTypes.ContentDelta))
            {
                content.Append(Text(runEvent.Data, "text"));
            }
        }

        return new RunTranscript(content.ToString(), variables);
    }

    // The node of a request port's id, <kind>:<nodeId>.
    private static string? Node(string? portId) => portId?.IndexOf(':', StringComparison.Ordinal) is { } separator and >= 0 ? portId[(separator + 1)..] : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Milliseconds(JsonElement data) =>
        data.TryGetProperty(nameof(NodeCompletedEvent.Duration), out var duration) && duration.ValueKind == JsonValueKind.String && TimeSpan.TryParse(duration.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var span)
            ? span.TotalMilliseconds
            : null;
}

/// <summary>
/// The run queries: the runs from the run table, and their events from the workflow host, whichever it is. The run row is
/// a projection the service writes once the host reports a rest, so while it reads queued or running the host's own
/// state says where the run stands.
/// </summary>
internal sealed class RunQueries(AiRuntimeDbContext context, IServiceProvider services) : IRunQueries
{
    private IWorkflowHost Host => (IWorkflowHost)services.GetService(typeof(IWorkflowHost))!;

    public async Task<RunSummary?> GetAsync(RunId run, CancellationToken cancellationToken)
    {
        if (await context.Runs.AsNoTracking().FirstOrDefaultAsync(row => row.Id == run, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        var summary = Summary(found);
        if (summary.Status is RunStatus.Queued or RunStatus.Running && await Host.GetStateAsync(run, found.WorkspaceId, cancellationToken).ConfigureAwait(false) is { } state)
        {
            summary = summary with { Status = StatusOf(state.Status) };
        }

        return summary;
    }

    public async Task<IReadOnlyList<RunSummary>> ListAsync(RunFilter filter, int offset, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var rows = context.Runs.AsNoTracking().Where(row => row.Kind == filter.Kind && row.DefinitionRef == filter.DefinitionId);
        if (filter.Status is { } status)
        {
            rows = rows.Where(row => row.Status == status);
        }

        if (filter.Session is { } session)
        {
            rows = rows.Where(row => row.SessionId == session);
        }

        if (filter.Sessions is { } sessions)
        {
            var allowed = sessions.ToList();
            rows = rows.Where(row => row.SessionId != null && allowed.Contains(row.SessionId.Value));
        }

        if (filter.From is { } from)
        {
            rows = rows.Where(row => row.CreatedAt >= from);
        }

        if (filter.To is { } to)
        {
            rows = rows.Where(row => row.CreatedAt < to);
        }

        var found = await rows.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Skip(offset).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Select(Summary)];
    }

    public async Task<IReadOnlyList<RunTraceEntry>> TraceAsync(RunId run, CancellationToken cancellationToken) =>
        RunTraceBuilder.Build(await EventsAsync(run, cancellationToken).ConfigureAwait(false));

    public async Task<RunTranscript> TranscriptAsync(RunId run, CancellationToken cancellationToken) =>
        RunTraceBuilder.Transcript(await EventsAsync(run, cancellationToken).ConfigureAwait(false));

    public Task<IReadOnlyList<RunId>> DeleteFinishedAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) =>
        DeleteFinishedAsync(kind, before, limit, acrossWorkspaces: true, cancellationToken);

    public Task<IReadOnlyList<RunId>> DeleteFinishedOfWorkspaceAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) =>
        DeleteFinishedAsync(kind, before, limit, acrossWorkspaces: false, cancellationToken);

    public Task<int> CountActiveAsync(CancellationToken cancellationToken) =>
        context.Runs.CountAsync(run => run.ParentRunId == null && (run.Status == RunStatus.Queued || run.Status == RunStatus.Running), cancellationToken);

    private async Task<IReadOnlyList<RunId>> DeleteFinishedAsync(RunKind kind, DateTimeOffset before, int limit, bool acrossWorkspaces, CancellationToken cancellationToken)
    {
        var finished = new[] { RunStatus.Succeeded, RunStatus.Failed, RunStatus.Cancelled, RunStatus.Expired };
        var ids = await Of(context.Runs, acrossWorkspaces).Where(row => row.Kind == kind && finished.Contains(row.Status) && row.FinishedAt < before && row.ParentRunId == null)
            .OrderBy(row => row.FinishedAt).Select(row => row.Id).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        // A run's children go with it.
        var all = ids.Concat(await Of(context.Runs, acrossWorkspaces).Where(row => row.ParentRunId != null && ids.Contains(row.ParentRunId.Value)).Select(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToList();
        await Of(context.RunEvents, acrossWorkspaces).Where(row => all.Contains(row.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await Of(context.PendingRequests, acrossWorkspaces).Where(row => all.Contains(row.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await Of(context.Checkpoints, acrossWorkspaces).Where(row => all.Contains(row.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await Of(context.RunEffects, acrossWorkspaces).Where(row => all.Contains(row.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await Of(context.Runs, acrossWorkspaces).Where(row => all.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return ids;
    }

    private static IQueryable<T> Of<T>(IQueryable<T> rows, bool acrossWorkspaces)
        where T : class, IWorkspaceOwned =>
        acrossWorkspaces ? rows.AcrossWorkspaces() : rows;

    // The run's events so far, from the host: up to the last it stored when asked, so that a run that goes on is not waited for.
    private async Task<List<HostEvent>> EventsAsync(RunId run, CancellationToken cancellationToken)
    {
        var events = new List<HostEvent>();
        if (await context.Runs.AsNoTracking().Where(row => row.Id == run).Select(row => (WorkspaceId?)row.WorkspaceId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is not { } workspace
            || await Host.GetStateAsync(run, workspace, cancellationToken).ConfigureAwait(false) is not { LastSequence: > 0 } state)
        {
            return events;
        }

        await foreach (var hostEvent in Host.ObserveAsync(run, workspace, 0, cancellationToken).ConfigureAwait(false))
        {
            events.Add(hostEvent);
            if (hostEvent.Sequence >= state.LastSequence)
            {
                break;
            }
        }

        return events;
    }

    private static RunStatus StatusOf(HostRunStatus status) => status switch
    {
        HostRunStatus.Pending => RunStatus.Queued,
        HostRunStatus.Running => RunStatus.Running,
        HostRunStatus.Suspended => RunStatus.Suspended,
        HostRunStatus.Completed => RunStatus.Succeeded,
        HostRunStatus.Failed => RunStatus.Failed,
        HostRunStatus.Cancelled => RunStatus.Cancelled,
        _ => RunStatus.Expired,
    };

    private static RunSummary Summary(Run row) => new(
        row.Id,
        row.Kind,
        row.DefinitionRef,
        row.DefinitionHash,
        row.SessionId,
        row.Status,
        row.Trigger,
        Json(row.Inputs),
        row.Outputs is { } outputs ? Json(outputs) : null,
        row.Error is { } error ? Json(error) : null,
        row.Usage is { } usage ? Json(usage) : null,
        row.StepCount,
        row.CreatedAt,
        row.StartedAt,
        row.FinishedAt);

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
