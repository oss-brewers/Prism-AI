using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Agents.Endpoints;

/// <summary>
/// The routes of agent runs, sessions and attachments (FR-AGT-040…042, 046, 049, 050, 054). Whoever may read an agent
/// runs it, in sessions of their own, and answers their own runs; whoever may edit it runs its draft, runs a node
/// alone, and sees and cancels every run. A run's events are server-sent events, which a client resumes after the last
/// it saw with <c>Last-Event-ID</c>.
/// </summary>
internal sealed class RunEndpointModule : IEndpointModule
{
    private const string Kind = AgentsResources.Agent;

    private const string EventStream = "text/event-stream";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var read = AgentsEndpointModule.ReadScope;
        var agents = endpoints.MapApiGroup("agents/{agentId}", "Agents").Protected();
        agents.MapPost("/runs", StartAsync).WithName("StartAgentRun")
            .Produces<RunDto>().ProducesAlternate<RouteHandlerBuilder, RunEventDto>(StatusCodes.Status200OK, EventStream)
            .RequirePermission(Permission.Read, read, Kind)
            .InClass(EndpointClass.Inference);
        agents.MapGet("/runs", ListAsync).WithName("ListAgentRuns").Produces<Page<RunDto>>().RequirePermission(Permission.Read, read, Kind);
        agents.MapGet("/runs/{runId}", GetAsync).WithName("GetAgentRun").Produces<RunDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapGet("/runs/{runId}/events", EventsAsync).WithName("ObserveAgentRun")
            .Produces<RunEventDto>(StatusCodes.Status200OK, EventStream).RequirePermission(Permission.Read, read, Kind);
        agents.MapGet("/runs/{runId}/trace", TraceAsync).WithName("GetAgentRunTrace").Produces<RunTraceDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapPost("/runs/{runId}/responses", RespondAsync).WithName("RespondToAgentRun")
            .Produces<RunEventDto>(StatusCodes.Status200OK, EventStream).RequirePermission(Permission.Read, read, Kind);
        agents.MapPost("/runs/{runId}/approvals", ApproveAsync).WithName("ApproveAgentRun")
            .Produces<RunEventDto>(StatusCodes.Status200OK, EventStream).RequirePermission(Permission.Read, read, Kind);
        agents.MapPost("/runs/{runId}:cancel", CancelAsync).WithName("CancelAgentRun").Produces<RunDto>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Read, read, Kind);
        agents.MapPost("/nodes/{nodeId}:debug", DebugAsync).WithName("DebugAgentNode").Produces<DebugNodeResponse>()
            .RequirePermission(Permission.Edit, AgentsEndpointModule.WriteScope, Kind);

        // Sessions (FR-AGT-046): each the caller's own.
        agents.MapGet("/sessions", ListSessionsAsync).WithName("ListAgentSessions").Produces<IReadOnlyList<SessionDto>>().RequirePermission(Permission.Read, read, Kind);
        agents.MapPost("/sessions", CreateSessionAsync).WithName("CreateAgentSession").Produces<SessionDto>(StatusCodes.Status201Created).RequirePermission(Permission.Read, read, Kind);
        agents.MapGet("/sessions/{sessionId:guid}", GetSessionAsync).WithName("GetAgentSession").Produces<SessionDetailDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapPatch("/sessions/{sessionId:guid}", RenameSessionAsync).WithName("RenameAgentSession").Produces<SessionDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapDelete("/sessions/{sessionId:guid}", DeleteSessionAsync).WithName("DeleteAgentSession").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Read, read, Kind);

        // Attachments (FR-AGT-054): the body is the file, its name in the query.
        agents.MapPost("/attachments", UploadAsync).WithName("UploadAgentAttachment").Produces<AttachmentDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Read, read, Kind)
            .WithStreamedBody(services => services.GetRequiredService<IOptions<AgentsOptions>>().Value.MaximumAttachmentBytes + 1);
        agents.MapGet("/attachments/{attachmentId:guid}", GetAttachmentAsync).WithName("GetAgentAttachment").Produces<AttachmentDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapGet("/attachments/{attachmentId:guid}/text", AttachmentTextAsync).WithName("GetAgentAttachmentText").Produces<AttachmentTextDto>().RequirePermission(Permission.Read, read, Kind);
        agents.MapDelete("/attachments/{attachmentId:guid}", DeleteAttachmentAsync).WithName("DeleteAgentAttachment").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Read, read, Kind);
    }

    // The permission filter has resolved the workspace and the agent before a handler runs.
    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static AgentId Agent(string agentId) => AgentId.Parse(agentId);

    private static RunId Run(string runId) => RunId.TryParse(runId, out var id) ? id : default;

    private static async Task<IResult> StartAsync(string agentId, StartRunRequest request, AgentRuns runs, IWorkspaceContext workspace, HttpContext context)
    {
        var aborted = context.RequestAborted;
        var started = await runs.StartAsync(Workspace(workspace), Agent(agentId), request, aborted).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error.ToProblem();
        }

        var run = started.Value;
        context.Response.Headers["X-Run-Id"] = run.Run.ToString();
        context.Response.Headers["X-Session-Id"] = run.Session.ToString();
        if (!request.Stream)
        {
            // The run goes on if the client leaves: it was asked for whole.
            await foreach (var _ in run.Events.ConfigureAwait(false))
            {
            }

            await runs.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
            var answered = await runs.GetAsync(Agent(agentId), run.Run, CancellationToken.None).ConfigureAwait(false);
            return answered.IsFailure ? answered.Error.ToProblem() : Results.Ok(answered.Value);
        }

        await StreamAsync(context, run.Events, aborted).ConfigureAwait(false);
        if (!aborted.IsCancellationRequested)
        {
            await runs.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
        }

        return Results.Empty;
    }

    private static async Task<IResult> ListAsync(string agentId, PageRequest page, string? status, DateTimeOffset? from, DateTimeOffset? to, Guid? session, AgentRuns runs, HttpContext context) =>
        (await runs.ListAsync(Agent(agentId), status, from, to, session, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetAsync(string agentId, string runId, AgentRuns runs, HttpContext context) =>
        (await runs.GetAsync(Agent(agentId), Run(runId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    // A reconnecting client sends the last event it saw as Last-Event-ID; a client may also ask with ?after=.
    private static async Task<IResult> EventsAsync(string agentId, string runId, long? after, AgentRuns runs, HttpContext context)
    {
        var from = EventStreams.LastEventId(context.Request) is { } last && long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var seen) ? seen : after ?? 0;
        var observed = await runs.ObserveAsync(Agent(agentId), Run(runId), from, context.RequestAborted).ConfigureAwait(false);
        if (observed.IsFailure)
        {
            return observed.Error.ToProblem();
        }

        await StreamAsync(context, observed.Value, context.RequestAborted).ConfigureAwait(false);
        return Results.Empty;
    }

    private static async Task<IResult> TraceAsync(string agentId, string runId, AgentRuns runs, HttpContext context) =>
        (await runs.TraceAsync(Agent(agentId), Run(runId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static Task<IResult> RespondAsync(string agentId, string runId, RespondToRunRequest request, AgentRuns runs, HttpContext context) =>
        ReplyAsync(agentId, runId, request.RequestId, request.Payload, runs, context);

    private static Task<IResult> ApproveAsync(string agentId, string runId, ApproveRunRequest request, AgentRuns runs, HttpContext context) =>
        ReplyAsync(agentId, runId, request.RequestId, JsonSerializer.SerializeToElement(new { approved = request.Approved, reason = request.Reason }), runs, context);

    private static async Task<IResult> ReplyAsync(string agentId, string runId, string requestId, JsonElement payload, AgentRuns runs, HttpContext context)
    {
        var run = Run(runId);
        var resumed = await runs.ReplyAsync(Agent(agentId), run, requestId, payload, context.RequestAborted).ConfigureAwait(false);
        if (resumed.IsFailure)
        {
            return resumed.Error.ToProblem();
        }

        await StreamAsync(context, resumed.Value, context.RequestAborted).ConfigureAwait(false);
        if (!context.RequestAborted.IsCancellationRequested)
        {
            await runs.RecordAsync(run, CancellationToken.None).ConfigureAwait(false);
        }

        return Results.Empty;
    }

    private static async Task<IResult> CancelAsync(string agentId, string runId, AgentRuns runs, HttpContext context)
    {
        var cancelled = await runs.CancelAsync(Agent(agentId), Run(runId), context.RequestAborted).ConfigureAwait(false);
        return cancelled.Match(run => Results.Accepted(value: run), error => error.ToProblem());
    }

    private static async Task<IResult> DebugAsync(string agentId, string nodeId, DebugNodeRequest request, AgentRuns runs, IWorkspaceContext workspace, HttpContext context) =>
        (await runs.DebugAsync(Workspace(workspace), Agent(agentId), nodeId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListSessionsAsync(string agentId, Sessions sessions, HttpContext context) =>
        Results.Ok(await sessions.ListAsync(Agent(agentId), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CreateSessionAsync(string agentId, CreateSessionRequest request, Sessions sessions, IWorkspaceContext workspace, HttpContext context)
    {
        var created = await sessions.CreateAsync(Workspace(workspace), Agent(agentId), request, context.RequestAborted).ConfigureAwait(false);
        return created.Match(session => Results.Created(new Uri($"/api/v1/agents/{agentId}/sessions/{session.Id}", UriKind.Relative), session), error => error.ToProblem());
    }

    private static async Task<IResult> GetSessionAsync(string agentId, Guid sessionId, Sessions sessions, HttpContext context) =>
        (await sessions.GetAsync(Agent(agentId), sessionId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RenameSessionAsync(string agentId, Guid sessionId, RenameSessionRequest request, Sessions sessions, HttpContext context) =>
        (await sessions.RenameAsync(Agent(agentId), sessionId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteSessionAsync(string agentId, Guid sessionId, Sessions sessions, HttpContext context) =>
        (await sessions.DeleteAsync(Agent(agentId), sessionId, context.RequestAborted).ConfigureAwait(false)).Match(_ => Results.NoContent(), error => error.ToProblem());

    private static async Task<IResult> UploadAsync(string agentId, string? name, Attachments attachments, IWorkspaceContext workspace, HttpContext context)
    {
        var uploaded = await attachments.UploadAsync(Workspace(workspace), Agent(agentId), name ?? string.Empty, context.Request.ContentType, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
        return uploaded.Match(attachment => Results.Created(new Uri($"/api/v1/agents/{agentId}/attachments/{attachment.Id}", UriKind.Relative), attachment), error => error.ToProblem());
    }

    private static async Task<IResult> GetAttachmentAsync(string agentId, Guid attachmentId, Attachments attachments, HttpContext context) =>
        (await attachments.GetAsync(Agent(agentId), attachmentId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> AttachmentTextAsync(string agentId, Guid attachmentId, Attachments attachments, IWorkspaceContext workspace, HttpContext context) =>
        (await attachments.TextAsync(Workspace(workspace), Agent(agentId), attachmentId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAttachmentAsync(string agentId, Guid attachmentId, Attachments attachments, HttpContext context) =>
        (await attachments.DeleteAsync(Agent(agentId), attachmentId, context.RequestAborted).ConfigureAwait(false)).Match(_ => Results.NoContent(), error => error.ToProblem());

    internal static async Task StreamAsync(HttpContext context, IAsyncEnumerable<RunEvent> events, CancellationToken cancellationToken)
    {
        context.Response.Headers["X-Accel-Buffering"] = "no";
        try
        {
            await EventStreams.WriteAsync(context, SerializedAsync(events), heartbeat: null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client left; the run goes on, and the client may observe it again.
        }
    }

    private static async IAsyncEnumerable<ServerSentEvent> SerializedAsync(IAsyncEnumerable<RunEvent> events)
    {
        await foreach (var runEvent in events.ConfigureAwait(false))
        {
            yield return new ServerSentEvent(runEvent.Sequence.ToString(CultureInfo.InvariantCulture), runEvent.Type, JsonSerializer.Serialize(AgentRuns.EventDto(runEvent), _json));
        }
    }
}
