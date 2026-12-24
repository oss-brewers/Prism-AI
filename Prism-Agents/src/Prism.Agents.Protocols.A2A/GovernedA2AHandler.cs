using System.Security.Claims;
using A2A;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;

namespace Prism.Agents.Protocols.A2A;

/// <summary>The protocol's requests to one served agent, each governed as a call of the library's own interfaces (design 04, section 10.5; ORC-7):
/// the caller and its tenant come from the gate in front of the routes, never from the request; a message needs <c>runs.start</c> on the agent
/// and <c>runs.read_content</c>, since its answer is the run's output, and the gate audits a refusal; the message is then a run of the agent
/// through <see cref="IAgentRunner"/>, with the tenant's policy, quotas and audit like any other, in the session the message's context names
/// when it names one of the tenant's sessions. A task is a run: <c>GetTask</c> reads it through <see cref="IRunReader"/> and <c>CancelTask</c>
/// cancels it through <see cref="IRunControl"/>, each with its own permission, and a run of another tenant is not found. The SDK keeps no task of
/// its own, so nothing is held outside the run store. Streaming, the list of tasks, subscriptions and push notifications are not offered.</summary>
internal sealed class GovernedA2AHandler(string agent, A2AServingOptions options) : IA2ARequestHandler
{
    /// <summary>The prefix of a run's idempotency key from a message's identifier: a message sent again returns the first run.</summary>
    public const string IdempotencyPrefix = "a2a:";

    public async Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = Call();
        var text = A2AMessages.TextOf(request.Message);
        if (text.Length == 0)
        {
            throw new A2AException("The message has no text part; the agent takes text.", A2AErrorCode.InvalidParams);
        }

        if (text.Length > options.MaxInputLength)
        {
            throw new A2AException($"The message is longer than the {options.MaxInputLength} characters the agent takes.", A2AErrorCode.InvalidParams);
        }

        try
        {
            var gate = call.Services.GetRequiredService<IPermissionGate>();
            await gate.DemandAsync(call.User, call.Tenant, Permissions.RunsStart, new ResourceRef("agent", agent), cancellationToken);
            await gate.DemandAsync(call.User, call.Tenant, Permissions.RunsReadContent, new ResourceRef("agent", agent), cancellationToken);
            var handle = await call.Services.GetRequiredService<IAgentRunner>().StartAsync(new RunRequest
            {
                Agent = agent,
                Input = [new ChatMessage(ChatRole.User, text)],
                Session = SessionId.TryParse(request.Message.ContextId, out var session) ? session : null,
                IdempotencyKey = string.IsNullOrEmpty(request.Message.MessageId) ? null : IdempotencyPrefix + request.Message.MessageId,
                Caller = call.User,
                Headers = call.Headers,
                User = UserId.TryParse(Actor(call.User), out var user) ? new RunPrincipal(user) { DisplayName = call.User.Identity?.Name } : null,
                Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["protocol"] = "a2a" },
            }, cancellationToken);

            var time = call.Services.GetService<TimeProvider>() ?? TimeProvider.System;
            using var wait = new CancellationTokenSource(options.MaxWait, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(wait.Token, cancellationToken);
            try
            {
                return A2AMessages.Answer(await handle.WaitAsync(linked.Token), handle.Session);
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                var record = await call.Services.GetRequiredService<IRunReader>().GetAsync(call.User, handle.Id, cancellationToken);
                return new SendMessageResponse { Task = A2AMessages.Task(handle.Id, handle.Session, record?.Status ?? Runs.RunStatus.Running, null) };
            }
        }
        catch (AgentException refused)
        {
            throw Refusal(refused.Error);
        }
    }

    public async Task<AgentTask> GetTaskAsync(GetTaskRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = Call();
        var run = RunOf(request.Id);
        try
        {
            var reader = call.Services.GetRequiredService<IRunReader>();
            var record = await reader.GetAsync(call.User, run, cancellationToken) ?? throw NotFound(request.Id);
            if (!string.Equals(record.AgentName, agent, StringComparison.Ordinal))
            {
                throw NotFound(request.Id);
            }

            var ended = record.Status is Runs.RunStatus.Completed or Runs.RunStatus.Failed or Runs.RunStatus.Cancelled;
            return A2AMessages.Task(record, ended ? await reader.GetResultAsync(call.User, run, cancellationToken) : null);
        }
        catch (AgentException refused)
        {
            throw Refusal(refused.Error);
        }
    }

    public async Task<AgentTask> CancelTaskAsync(CancelTaskRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = Call();
        var run = RunOf(request.Id);
        try
        {
            var record = await call.Services.GetRequiredService<IRunReader>().GetAsync(call.User, run, cancellationToken);
            if (record is null || !string.Equals(record.AgentName, agent, StringComparison.Ordinal))
            {
                throw NotFound(request.Id);
            }

            await call.Services.GetRequiredService<IRunControl>().CancelAsync(call.User, run, "Cancelled over the Agent-to-Agent protocol.", cancellationToken);
            return await GetTaskAsync(new GetTaskRequest { Id = request.Id }, requestContext, cancellationToken);
        }
        catch (AgentException refused)
        {
            throw Refusal(refused.Error);
        }
    }

    public IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw Unsupported("Streaming");

    public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw Unsupported("The list of tasks");

    public IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw Unsupported("A subscription to a task");

    public Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(TaskPushNotificationConfig config, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw NoPush();

    public Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw NoPush();

    public Task<ListTaskPushNotificationConfigsResponse> ListTaskPushNotificationConfigsAsync(ListTaskPushNotificationConfigsRequest request, A2ARequestContext? requestContext,
        CancellationToken cancellationToken) => throw NoPush();

    public Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw NoPush();

    public Task<AgentCard> GetExtendedAgentCardAsync(GetExtendedAgentCardRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken) =>
        throw new A2AException("The agent has no extended card.", A2AErrorCode.ExtendedAgentCardNotConfigured);

    /// <summary>Who the caller is, as the library records it: <c>sub</c>, the name identifier, or the name.</summary>
    internal static string Actor(ClaimsPrincipal caller) =>
        caller.FindFirst("sub")?.Value ?? caller.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? caller.Identity?.Name ?? "anonymous";

    /// <summary>A refusal of the library as the protocol's error: a run, a session or a task that is not found is <c>TaskNotFound</c>, a cancel of
    /// a run that has ended <c>TaskNotCancelable</c>, anything else the request's error, each with the stable code first and the library's
    /// message, which names no content and no secret.</summary>
    internal static A2AException Refusal(AgentError error) => new($"{error.Code}: {error.Message}", error switch
    {
        { Kind: ErrorKind.NotFound } => A2AErrorCode.TaskNotFound,
        { Code: AgentErrorCodes.RunAlreadyEnded } => A2AErrorCode.TaskNotCancelable,
        _ => A2AErrorCode.InvalidRequest,
    });

    private static A2ACall Call() => A2ACall.Current
        ?? throw new InvalidOperationException("A request reached the served agent without passing the gate of MapA2AJsonRpc or MapA2AHttpJson.");

    private static RunId RunOf(string? id) => RunId.TryParse(id, out var run) ? run : throw NotFound(id);

    private static A2AException NotFound(string? id) => new($"There is no task '{id}'.", A2AErrorCode.TaskNotFound);

    private static A2AException Unsupported(string what) => new($"{what} is not offered by this agent.", A2AErrorCode.UnsupportedOperation);

    private static A2AException NoPush() => new("Push notifications are not offered by this agent.", A2AErrorCode.PushNotificationNotSupported);
}
