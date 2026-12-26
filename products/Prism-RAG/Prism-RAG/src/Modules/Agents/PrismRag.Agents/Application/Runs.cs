using PrismRag.Abstractions.Access;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Agents;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.AI.Conversations;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>A run that was started: its id, its session, and its events from the first.</summary>
internal sealed record StartedRun(RunId Run, Guid Session, IAsyncEnumerable<RunEvent> Events);

/// <summary>
/// Who starts a run that no member starts (WP-6.11): a webhook's call, an embed's visitor or a schedule (WP-8.10). The run is the agent owner's,
/// in a session kept apart by <paramref name="ExternalUser"/>, of the published version only.
/// </summary>
/// <param name="User">The user the run is recorded under: the agent's owner.</param>
/// <param name="ExternalUser">Whose session it is: <c>webhook:{id}</c>, <c>embed:{token}</c> or <c>schedule:{id}</c>.</param>
/// <param name="Trigger">The trigger the run records.</param>
internal sealed record RunActor(UserId User, string ExternalUser, string Trigger);

/// <summary>The triggers an agent run records, from which its mode is read.</summary>
internal static class RunTriggers
{
    public const string Api = "api";

    public const string Test = "test";

    public const string Debug = "debug";

    public const string Webhook = "webhook";

    public const string Embed = "embed";

    public const string Schedule = "schedule";

    public static string ModeOf(string? trigger) => trigger switch
    {
        Test => "test",
        Debug => "debug",
        _ => "published",
    };
}

/// <summary>
/// The canvases of nodes run alone (FR-AGT-042), by definition hash: a debug run is interactive, so the process that
/// started it is the one that compiles it, and finds its canvas here.
/// </summary>
internal sealed class DebugCanvases(TimeProvider timeProvider)
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (CanvasDocument Document, DateTimeOffset Until)> _documents = new(StringComparer.Ordinal);

    public string Add(CanvasDocument document)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var stale in _documents.Where(pair => pair.Value.Until < now).Select(pair => pair.Key).ToList())
        {
            _documents.TryRemove(stale, out _);
        }

        var hash = CanvasSerializer.DefinitionHash(document);
        _documents[hash] = (document, now + _lifetime);
        return hash;
    }

    public CanvasDocument? Find(string hash) => _documents.TryGetValue(hash, out var found) ? found.Document : null;
}

/// <summary>
/// The runs of agents (FR-AGT-040…042, 046, 049, 050): started in a session, of the published version or the draft,
/// observed, answered, cancelled, listed and traced. A run is its session's user's; whoever may edit the agent sees, and
/// may cancel, every run of it.
/// </summary>
internal sealed class AgentRuns(
    AgentsDbContext context,
    IWorkspaceContext workspace,
    IPermissionService permissions,
    IWorkflowRunService runs,
    IRunQueries queries,
    DebugCanvases debugCanvases,
    IOptions<AgentsOptions> options,
    TimeProvider timeProvider)
{
    private static readonly Error _runNotFound = Error.NotFound(AgentsErrors.RunNotFound, "The agent has no run of this id, or you cannot see it.");

    private readonly IdFactory _ids = new(timeProvider);

    /// <summary>Starts a run (FR-AGT-040): checks the mode and Begin's form, continues or begins the session, records the user's message, and starts it.</summary>
    public async Task<Result<StartedRun>> StartAsync(WorkspaceId workspaceId, AgentId agentId, StartRunRequest request, CancellationToken cancellationToken, RunActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((actor?.User ?? workspace.User) is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An agent is run by a user.");
        }

        if (actor is not null && request.Mode is { Length: > 0 } and not "published")
        {
            return new ValidationError("mode", "A webhook, an embed or a schedule runs the published version only.");
        }

        var external = actor?.ExternalUser;

        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var definition = await DefinitionAsync(agent, request.Mode, cancellationToken).ConfigureAwait(false);
        if (definition.IsFailure)
        {
            return definition.Error;
        }

        var (document, hash, trigger) = definition.Value;
        // A webhook's body holds what its caller sends: Begin takes the fields it declares, and the rest is the caller's.
        var fields = BeginInputForm.Fields(document);
        if (actor?.Trigger == RunTriggers.Webhook && request.Inputs is { ValueKind: JsonValueKind.Object } body)
        {
            var declared = fields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
            request = request with { Inputs = JsonSerializer.SerializeToElement(body.EnumerateObject().Where(property => declared.Contains(property.Name)).ToDictionary(property => property.Name, property => property.Value)) };
        }

        var failures = BeginInputForm.Check(fields, request.Inputs ?? Agents.EmptyObject);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.InputsInvalid);
        }

        AgentSession session;
        if (request.Session is { } sessionId)
        {
            if (await context.Sessions.Live().FirstOrDefaultAsync(found => found.Id == sessionId && found.AgentId == agentId && found.UserId == user && found.ExternalUser == external, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                return Sessions.NotFound;
            }

            session = found;
        }
        else
        {
            session = new AgentSession(_ids.NewGuid(), workspaceId, agentId, user, AgentSession.TitleOf(request.Query, agent.Name), timeProvider.GetUtcNow());
            session.External(external);
            context.Sessions.Add(session);
        }

        var fileIds = request.Files ?? [];
        var files = await context.Attachments.Where(file => fileIds.Contains(file.Id) && file.AgentId == agentId && file.CreatedBy == user).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (files.Count != fileIds.Distinct().Count() || files.Any(file => file.Session is { } kept && kept != session.Id))
        {
            return Error.NotFound(AgentsErrors.AttachmentNotFound, "An attachment does not exist, is someone else's, or is kept with another session.");
        }

        var history = await HistoryAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var run = RunId.New(_ids);
        var now = timeProvider.GetUtcNow();
        foreach (var file in files)
        {
            file.KeepWith(session.Id);
        }

        if (!string.IsNullOrEmpty(request.Query) || files.Count > 0)
        {
            context.Messages.Add(session.Message(_ids.NewGuid(), SessionMessage.User, request.Query ?? string.Empty, run, [.. files.Select(file => file.Id)], now));
        }

        var input = new AgentRunInput
        {
            Query = request.Query,
            Inputs = request.Inputs ?? Agents.EmptyObject,
            Files = [.. files.Select(file => new AgentRunFile(file.Id.ToString(), file.Name, file.MediaType, file.SizeBytes))],
            History = history,
            ConversationTurns = session.Turns,
            Variables = Agents.Json(session.Variables),
            UserId = user.ToString(),
            Session = session.Id,
        };
        session.Began(now);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var started = await PrimeAsync(
            runs.StartAsync(new RunRequest(workspaceId, new WorkflowRef(agentId.ToString(), hash, RunKind.Agent), input.ToJson()) { Run = run, Session = session.Id, Trigger = actor?.Trigger ?? trigger }, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return started.IsFailure ? started.Error : new StartedRun(run, session.Id, started.Value ?? EmptyAsync());
    }

    /// <summary>The events of a run after a sequence, then as they come until it rests (FR-API-005).</summary>
    public async Task<Result<IAsyncEnumerable<RunEvent>>> ObserveAsync(AgentId agentId, RunId run, long after, CancellationToken cancellationToken)
    {
        var found = await VisibleAsync(agentId, run, cancellationToken).ConfigureAwait(false);
        return found.IsFailure ? found.Error : Result.Success(runs.ObserveAsync(run, after, cancellationToken));
    }

    /// <summary>Answers a request the run waits for (FR-AGT-049, 050); the run resumes, and its events stream from there.</summary>
    public async Task<Result<IAsyncEnumerable<RunEvent>>> ReplyAsync(AgentId agentId, RunId run, string requestId, JsonElement payload, CancellationToken cancellationToken, RunActor? actor = null)
    {
        var found = actor is null ? await OwnAsync(agentId, run, cancellationToken).ConfigureAwait(false) : await ExternalAsync(agentId, run, actor, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var resumed = await PrimeAsync(runs.ResumeAsync(run, new ExternalReply(requestId, payload), cancellationToken), cancellationToken).ConfigureAwait(false);
        if (resumed.IsFailure)
        {
            return resumed.Error;
        }

        return resumed.Value is { } events
            ? Result.Success(events)
            : Error.Conflict(AgentsErrors.RequestNotPending, "The run is not waiting for this request: it was answered already, or never asked.");
    }

    /// <summary>Asks a run to stop; a run that ended already is left as it is.</summary>
    public async Task<Result<RunDto>> CancelAsync(AgentId agentId, RunId run, CancellationToken cancellationToken)
    {
        var found = await VisibleAsync(agentId, run, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        if (!found.Value.IsFinished)
        {
            await runs.CancelAsync(run, cancellationToken).ConfigureAwait(false);
        }

        return Dto(await queries.GetAsync(run, cancellationToken).ConfigureAwait(false) ?? found.Value);
    }

    /// <summary>A run, with its answer once it rests.</summary>
    public async Task<Result<RunDto>> GetAsync(AgentId agentId, RunId run, CancellationToken cancellationToken)
    {
        var found = await VisibleAsync(agentId, run, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var content = found.Value.Status is RunStatus.Queued or RunStatus.Running ? null : (await queries.TranscriptAsync(run, cancellationToken).ConfigureAwait(false)).Content;
        return Dto(found.Value) with { Content = content };
    }

    /// <summary>A page of the agent's runs the caller may see, newest first.</summary>
    public async Task<Result<Page<RunDto>>> ListAsync(AgentId agentId, string? status, DateTimeOffset? from, DateTimeOffset? to, Guid? session, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        RunStatus? wanted = null;
        if (status is { Length: > 0 })
        {
            if (!Enum.TryParse<RunStatus>(status, ignoreCase: true, out var parsed))
            {
                return new ValidationError("status", "The status is queued, running, suspended, succeeded, failed, cancelled or expired.");
            }

            wanted = parsed;
        }

        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        // Whoever may edit the agent sees its every run; anyone else the runs of their own sessions.
        var filter = new RunFilter(RunKind.Agent, agentId.ToString()) { Status = wanted, From = from, To = to, Session = session };
        if (!await CanEditAsync(agent, cancellationToken).ConfigureAwait(false))
        {
            var own = await context.Sessions.Where(found => found.AgentId == agentId && found.UserId == workspace.User).Select(found => found.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (session is { } asked && !own.Contains(asked))
            {
                own = [];
            }

            filter = filter with { Sessions = session is { } one ? [.. own.Where(id => id == one)] : own };
        }

        var offset = page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && int.TryParse(decoded, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var found = await queries.ListAsync(filter, offset, page.Limit, cancellationToken).ConfigureAwait(false);
        return new Page<RunDto>(
            [.. found.Take(page.Limit).Select(Dto)],
            found.Count > page.Limit ? Cursors.Encode((offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            null);
    }

    /// <summary>A run's trace (FR-AGT-041).</summary>
    public async Task<Result<RunTraceDto>> TraceAsync(AgentId agentId, RunId run, CancellationToken cancellationToken)
    {
        var found = await VisibleAsync(agentId, run, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var entries = await queries.TraceAsync(run, cancellationToken).ConfigureAwait(false);
        return new RunTraceDto(run, StatusName(found.Value.Status), [.. entries.Select(entry => new TraceEntryDto(entry.NodeId, entry.Step, entry.Status, entry.StartedAt, entry.FinishedAt, entry.DurationMs, entry.Port, entry.Inputs, entry.Outputs, entry.Usage, entry.Error))]);
    }

    /// <summary>
    /// Runs one node of the draft alone (FR-AGT-042): its configuration as the draft has it, after <c>debug.seed</c>
    /// writes the values its references read; answered once the run rests.
    /// </summary>
    public async Task<Result<DebugNodeResponse>> DebugAsync(WorkspaceId workspaceId, AgentId agentId, string nodeId, DebugNodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var draft = CanvasSerializer.Deserialize(agent.Draft);
        if (draft.Nodes.FirstOrDefault(node => node.Id == nodeId) is not { } target || target.Type == PipelineNodeTypes.Begin)
        {
            return Error.NotFound(AgentsErrors.NodeNotFound, $"The draft has no node '{nodeId}' to run alone.");
        }

        var seed = new CanvasNode("debug-seed", DebugSeedNodeFactory.TypeId);
        var document = draft with { Nodes = [seed, target], Edges = [new CanvasEdge(seed.Id, target.Id)], Layout = null };
        var hash = debugCanvases.Add(document);
        var input = new AgentRunInput
        {
            UserId = workspace.User?.ToString(),
            Debug = JsonSerializer.SerializeToElement(new { nodes = request.Nodes ?? Agents.EmptyObject, sys = request.Sys ?? Agents.EmptyObject, conv = request.Conv ?? Agents.EmptyObject }),
        };
        var run = RunId.New(_ids);
        var events = new List<RunEventDto>();
        var started = await PrimeAsync(
            runs.StartAsync(new RunRequest(workspaceId, new WorkflowRef(agentId.ToString(), hash, RunKind.Agent), input.ToJson()) { Run = run, Trigger = RunTriggers.Debug }, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error;
        }

        await foreach (var runEvent in started.Value!.ConfigureAwait(false))
        {
            events.Add(EventDto(runEvent));
        }

        var summary = await queries.GetAsync(run, cancellationToken).ConfigureAwait(false);
        var outputs = (await queries.TraceAsync(run, cancellationToken).ConfigureAwait(false)).LastOrDefault(entry => entry.NodeId == nodeId)?.Outputs;
        return new DebugNodeResponse(run, StatusName(summary?.Status ?? RunStatus.Running), outputs is null ? null : Parse(outputs), events);
    }

    /// <summary>
    /// Writes what a run that ended left in its session: its answer as the session's next message, and the conversation
    /// variables it set. A run already recorded, or one without a session, changes nothing; nor does one another replica
    /// records at the same moment, whose changes the context forgets so that a later save of it does not repeat them.
    /// </summary>
    public async Task RecordAsync(RunId run, CancellationToken cancellationToken)
    {
        if (await queries.GetAsync(run, cancellationToken).ConfigureAwait(false) is not { IsFinished: true, Session: { } sessionId }
            || await context.Sessions.FirstOrDefaultAsync(session => session.Id == sessionId, cancellationToken).ConfigureAwait(false) is not { } session
            || await RecordedAsync(run, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var transcript = await queries.TranscriptAsync(run, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var message = session.Message(_ids.NewGuid(), SessionMessage.Assistant, transcript.Content, run, [], now);
        context.Messages.Add(message);
        session.Remember(transcript.Variables, now);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // The failed insert and the session's changes leave the change tracker: left there, the next save of this
            // context, such as the inbox's of the consumer that called it, would repeat them and fail (D-R1-27).
            context.Entry(message).State = EntityState.Detached;
            await context.Entry(session).ReloadAsync(cancellationToken).ConfigureAwait(false);
            if (!await RecordedAsync(run, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            // Another replica recorded the run first.
        }
    }

    // Whether the run's answer is in its session already.
    private Task<bool> RecordedAsync(RunId run, CancellationToken cancellationToken) =>
        context.Messages.AnyAsync(message => message.RunId == run && message.Role == SessionMessage.Assistant, cancellationToken);

    public static RunEventDto EventDto(RunEvent runEvent) => new(runEvent.Run, runEvent.Sequence, runEvent.At, runEvent.Type, runEvent.NodeId, runEvent.Data);

    public static string StatusName(RunStatus status) => status switch
    {
        RunStatus.Queued => "queued",
        RunStatus.Running => "running",
        RunStatus.Suspended => "suspended",
        RunStatus.Succeeded => "succeeded",
        RunStatus.Failed => "failed",
        RunStatus.Cancelled => "cancelled",
        _ => "expired",
    };

    private static RunDto Dto(RunSummary run) => new(run.Id, StatusName(run.Status), run.Session, RunTriggers.ModeOf(run.Trigger), run.DefinitionHash, run.CreatedAt, run.FinishedAt, run.Steps)
    {
        Outputs = run.Outputs,
        Error = run.Error,
        Usage = run.Usage,
    };

    internal static JsonElement Parse(string summary)
    {
        try
        {
            using var document = JsonDocument.Parse(summary);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(summary);
        }
    }

    // Starts reading a stream of events, so that what the run service refuses (admission, a reply's shape) is answered
    // before a response begins. A stream with no event is null.
    private static async Task<Result<IAsyncEnumerable<RunEvent>?>> PrimeAsync(IAsyncEnumerable<RunEvent> events, CancellationToken cancellationToken)
    {
        var enumerator = events.GetAsyncEnumerator(cancellationToken);
        bool any;
        try
        {
            any = await enumerator.MoveNextAsync().ConfigureAwait(false);
        }
        catch (RunAdmissionException refused)
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
            return Error.RateLimited(refused.Code, refused.Message);
        }
        catch (RunReplyRejectedException rejected)
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
            return new ValidationError([.. rejected.Faults.Select(fault => new KeyValuePair<string, string>("payload", fault))], AgentsErrors.ReplyInvalid);
        }

        if (!any)
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
            return Result.Success<IAsyncEnumerable<RunEvent>?>(null);
        }

        return Result.Success<IAsyncEnumerable<RunEvent>?>(RestAsync(enumerator, cancellationToken));
    }

#pragma warning disable CS1998 // An empty stream awaits nothing.
    private static async IAsyncEnumerable<RunEvent> EmptyAsync()
    {
        yield break;
    }
#pragma warning restore CS1998

    private static async IAsyncEnumerable<RunEvent> RestAsync(IAsyncEnumerator<RunEvent> enumerator, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using (enumerator.ConfigureAwait(false))
        {
            yield return enumerator.Current;
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return enumerator.Current;
            }
        }
    }

    private async Task<Result<(CanvasDocument Document, string Hash, string Trigger)>> DefinitionAsync(Agent agent, string? mode, CancellationToken cancellationToken)
    {
        switch (mode)
        {
            case null or "" or "published":
                if (agent.PublishedVersion is not { } number
                    || await Agents.FindVersionAsync(context, agent.Id, number, cancellationToken).ConfigureAwait(false) is not { } version)
                {
                    return Error.Conflict(AgentsErrors.NotPublished, "The agent has no published version; publish it, or run the draft in test mode.");
                }

                return (CanvasSerializer.Deserialize(version.Definition), version.DefinitionHash, RunTriggers.Api);
            case "test":
                var allowed = await permissions.EnsureAsync(Permission.Edit, Agents.Reference(agent), cancellationToken).ConfigureAwait(false);
                if (allowed.IsFailure)
                {
                    return allowed.Error;
                }

                return (CanvasSerializer.Deserialize(agent.Draft), agent.DraftHash, RunTriggers.Test);
            default:
                return new ValidationError("mode", "The mode is 'published' or 'test'.");
        }
    }

    // The session's messages within the history budget, counted roughly: an agent node counts them with its model's tokenizer.
    private async Task<IReadOnlyList<HistoryMessage>> HistoryAsync(Guid session, CancellationToken cancellationToken)
    {
        var messages = await context.Messages.AsNoTracking().Where(message => message.SessionId == session).OrderBy(message => message.Seq)
            .Select(message => new HistoryMessage(message.Role, message.Content, null)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return ConversationHistoryProvider.Within(messages, options.Value.HistoryTokenBudget, text => (text.Length + 3) / 4);
    }

    private async Task<bool> CanEditAsync(Agent agent, CancellationToken cancellationToken) =>
        (await permissions.EnsureAsync(Permission.Edit, Agents.Reference(agent), cancellationToken).ConfigureAwait(false)).IsSuccess;

    // A run of the agent that the caller may see: one of their sessions, or any when they may edit the agent.
    private async Task<Result<RunSummary>> VisibleAsync(AgentId agentId, RunId run, CancellationToken cancellationToken)
    {
        if (await queries.GetAsync(run, cancellationToken).ConfigureAwait(false) is not { Kind: RunKind.Agent } found || found.DefinitionId != agentId.ToString()
            || await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return _runNotFound;
        }

        return await IsOwnAsync(found, cancellationToken).ConfigureAwait(false) || await CanEditAsync(agent, cancellationToken).ConfigureAwait(false) ? found : _runNotFound;
    }

    // A run of the agent that the caller may answer: one of their own sessions, or a run without one (a node run alone) when they may edit the agent.
    private async Task<Result<RunSummary>> OwnAsync(AgentId agentId, RunId run, CancellationToken cancellationToken)
    {
        var found = await VisibleAsync(agentId, run, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        return await IsOwnAsync(found.Value, cancellationToken).ConfigureAwait(false) || found.Value.Session is null
            ? found
            : Error.Forbidden(AgentsErrors.RunNotYours, "Someone else started this run; only they answer it.");
    }

    // A run of the agent in a session of the external caller's.
    private async Task<Result<RunSummary>> ExternalAsync(AgentId agentId, RunId run, RunActor actor, CancellationToken cancellationToken) =>
        await queries.GetAsync(run, cancellationToken).ConfigureAwait(false) is { Kind: RunKind.Agent, Session: { } session } found && found.DefinitionId == agentId.ToString()
        && await context.Sessions.AnyAsync(candidate => candidate.Id == session && candidate.ExternalUser == actor.ExternalUser, cancellationToken).ConfigureAwait(false)
            ? found
            : _runNotFound;

    private async Task<bool> IsOwnAsync(RunSummary run, CancellationToken cancellationToken) =>
        run.Session is { } session && workspace.User is { } user
        && await context.Sessions.AnyAsync(found => found.Id == session && found.UserId == user, cancellationToken).ConfigureAwait(false);
}
