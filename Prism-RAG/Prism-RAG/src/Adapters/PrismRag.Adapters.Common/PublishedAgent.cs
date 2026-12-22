using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters;

/// <summary>
/// A published agent as an Agent Framework agent (WP-10.6), for the protocol adapters: a run is the caller's own run of
/// the agent's published version, started through <see cref="IAgentCompletions"/> as the run routes and the
/// OpenAI-compatible API start one, metered and recorded in the caller's session. The last user message is the run's
/// query; the session carries the caller's session, so that a later message of the same conversation continues it. The
/// answer streams as text, the model's reasoning as reasoning content; a run that waits for a person ends with a message
/// that says what it waits for and the route that answers it. A run that fails throws <see cref="PublishedAgentException"/>.
/// </summary>
public sealed class PublishedAgent : AIAgent
{
    /// <summary>The additional property of an update that says what the run waits for, when it waits.</summary>
    public const string PendingRequestProperty = "prismrag.pending_request";

    private readonly AgentId _agent;
    private readonly IAgentCompletions _completions;

    /// <summary>Creates the agent.</summary>
    /// <param name="agent">The published agent.</param>
    /// <param name="name">Its name, if known.</param>
    /// <param name="description">Its description, if known.</param>
    /// <param name="completions">The runs of the request's caller.</param>
    public PublishedAgent(AgentId agent, string? name, string? description, IAgentCompletions completions)
    {
        ArgumentNullException.ThrowIfNull(completions);
        _agent = agent;
        _completions = completions;
        Name = name;
        Description = description;
    }

    /// <inheritdoc />
    public override string? Name { get; }

    /// <inheritdoc />
    public override string? Description { get; }

    /// <inheritdoc />
    protected override string? IdCore => _agent.ToString();

    /// <inheritdoc />
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AgentSession>(new PublishedAgentSession());

    /// <inheritdoc />
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default)
    {
        var known = session is PublishedAgentSession { SessionId: { } id } ? id.ToString() : null;
        return ValueTask.FromResult(JsonSerializer.SerializeToElement(new SessionState(known), PublishedAgentJson.Default.SessionState));
    }

    /// <inheritdoc />
    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default)
    {
        var state = serializedState.ValueKind == JsonValueKind.Object ? serializedState.Deserialize(PublishedAgentJson.Default.SessionState) : null;
        return ValueTask.FromResult<AgentSession>(new PublishedAgentSession { SessionId = Guid.TryParse(state?.SessionId, out var id) ? id : null });
    }

    /// <inheritdoc />
    protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default) =>
        await RunCoreStreamingAsync(messages, session, options, cancellationToken).ToAgentResponseAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var query = messages.LastOrDefault(message => message.Role == ChatRole.User)?.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new PublishedAgentException("The last message is the user's question, as text.", PublishedAgentException.QueryRequired);
        }

        var state = session as PublishedAgentSession;
        var started = await _completions.StartAsync(_agent, query, state?.SessionId, cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            throw new PublishedAgentException(started.Error.Message, started.Error.Code);
        }

        var run = started.Value;
        if (state is not null)
        {
            state.SessionId = run.Session;
        }

        var reader = new RunEventReader(_agent, run);
        await foreach (var runEvent in run.Events.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (reader.Read(runEvent) is { } update)
            {
                yield return Stamp(update, run);
            }
        }

        // The run rests: its answer goes to the caller's session, as the run routes record it.
        await _completions.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
        if (reader.Failure is { } failure)
        {
            throw new PublishedAgentException(failure.Message, failure.Code);
        }

        if (reader.Waiting() is { } waiting)
        {
            yield return Stamp(waiting, run);
        }
    }

    private AgentResponseUpdate Stamp(AgentResponseUpdate update, AgentCompletionRun run)
    {
        update.AgentId = Id;
        update.ResponseId = run.Run.ToString();
        update.MessageId = "msg_" + run.Run.Value.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
        update.AuthorName = Name;
        return update;
    }

    internal sealed record SessionState(string? SessionId);
}

/// <summary>The session of a <see cref="PublishedAgent"/>: the caller's session of the agent, once a run has started one.</summary>
public sealed class PublishedAgentSession : AgentSession
{
    /// <summary>The caller's session, which the next run continues; null before the first.</summary>
    public Guid? SessionId { get; set; }
}

/// <summary>A run of a published agent did not start or did not end with an answer.</summary>
public sealed class PublishedAgentException : Exception
{
    /// <summary>The code of a request without a user question.</summary>
    public const string QueryRequired = "agent.query_required";

    /// <summary>Creates the exception.</summary>
    public PublishedAgentException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public PublishedAgentException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public PublishedAgentException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with a message and the stable code of the failure.</summary>
    public PublishedAgentException(string message, string? code)
        : base(message) => Code = code;

    /// <summary>The stable code of the failure, such as <c>agent.not_found</c> or <c>run.failed</c>.</summary>
    public string? Code { get; }
}

/// <summary>Reads a run's events into the updates of an Agent Framework response.</summary>
internal sealed class RunEventReader(AgentId agent, AgentCompletionRun run)
{
    private static readonly string[] _promptFields = ["prompt", "message", "question", "title", "text"];

    private (string Kind, string? RequestId, string? Prompt)? _pending;

    /// <summary>Why the run ended without an answer, once it did.</summary>
    public (string Message, string Code)? Failure { get; private set; }

    /// <summary>The update an event adds, if any.</summary>
    public AgentResponseUpdate? Read(RunEventDto runEvent)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        var data = runEvent.Data;
        switch (runEvent.Type)
        {
            case RunEventTypes.ContentDelta when Text(data, "text") is { Length: > 0 } text:
                return new AgentResponseUpdate(ChatRole.Assistant, text);
            case RunEventTypes.ReasoningDelta when Text(data, "text") is { Length: > 0 } reasoning:
                return new AgentResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(reasoning)]);
            case RunEventTypes.InputRequested or RunEventTypes.ApprovalRequested:
                _pending = (runEvent.Type == RunEventTypes.ApprovalRequested ? "approval" : "input", Text(data, "requestId"), Prompt(data));
                return null;
            case RunEventTypes.RunFailed or RunEventTypes.RunCancelled or RunEventTypes.RunExpired:
                Failure = (Text(data, "detail") ?? Text(data, "title") ?? "The agent's run failed.", Text(data, "code") ?? runEvent.Type);
                return null;
            default:
                return null;
        }
    }

    /// <summary>The message that says what the run waits for, when it waits for a person.</summary>
    public AgentResponseUpdate? Waiting()
    {
        if (_pending is not { } pending)
        {
            return null;
        }

        var what = pending.Kind == "approval" ? "an approval" : "your input";
        var route = $"/api/v1/agents/{agent}/runs/{run.Run}/{(pending.Kind == "approval" ? "approvals" : "responses")}";
        var text = pending.Prompt is null
            ? $"The agent waits for {what}. Answer request {pending.RequestId} with POST {route}."
            : $"The agent waits for {what}: {pending.Prompt} Answer request {pending.RequestId} with POST {route}.";
        return new AgentResponseUpdate(ChatRole.Assistant, text)
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [PublishedAgent.PendingRequestProperty] = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["run_id"] = run.Run.ToString(),
                    ["request_id"] = pending.RequestId,
                    ["kind"] = pending.Kind,
                },
            },
        };
    }

    private static string? Prompt(JsonElement data)
    {
        if (!data.TryGetProperty("data", out var request) || request.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var asked = request.TryGetProperty("nodeId", out _) && request.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : request;
        return _promptFields.Select(name => Text(asked, name)).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>The JSON of a <see cref="PublishedAgent"/>'s session.</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(PublishedAgent.SessionState))]
internal sealed partial class PublishedAgentJson : System.Text.Json.Serialization.JsonSerializerContext;
