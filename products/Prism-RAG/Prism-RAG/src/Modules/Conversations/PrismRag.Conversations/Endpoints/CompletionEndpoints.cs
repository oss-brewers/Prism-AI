using PrismRag.Abstractions.Access;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Endpoints;

/// <summary>
/// The completion routes (FR-CHAT-005…011, 014, 021): a question to an assistant, answered as server-sent events or,
/// with <c>stream: false</c>, as JSON once the answer is stored; and the cancellation of a running answer. A client that
/// reconnects with <c>Last-Event-ID</c> and the conversation is given the events after that one. A client that leaves
/// cancels the answer, unless it reconnects within the grace period.
/// </summary>
internal sealed class CompletionEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var assistants = endpoints.MapApiGroup("assistants", "Conversations").Protected();
        assistants.MapPost("/{assistantId}/completions", CompleteAsync).WithName("CreateCompletion")
            .Produces<CompletionResponse>().ProducesAlternate<RouteHandlerBuilder, CompletionEvent>(StatusCodes.Status200OK, "text/event-stream")
            .RequirePermission(Permission.Read, ConversationsEndpointModule.ChatScope, ConversationsResources.Assistant)
            .RequireQuota(QuotaAdmissionPoint.CompletionStart)
            .InClass(EndpointClass.Inference);
        assistants.MapPost("/{assistantId}/completions:cancel", CancelAsync).WithName("CancelCompletion").Produces(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Read, ConversationsEndpointModule.ChatScope, ConversationsResources.Assistant);
    }

    private static async Task<IResult> CompleteAsync(string assistantId, CompletionRequest request, CompletionService completions, CompletionRuns runs, IWorkspaceContext workspace, IOptions<CompletionOptions> options, HttpContext context)
    {
        var assistant = AssistantId.Parse(assistantId);
        var aborted = context.RequestAborted;
        CompletionRun run;
        long after = 0;
        if (EventStreams.LastEventId(context.Request) is { } last && request.Conversation is { } conversation && workspace.User is { } user)
        {
            // A reconnecting client: the events after the last it saw, if the answer is still kept.
            if (runs.Find(conversation, assistant, user) is not { } kept || !long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out after))
            {
                return Error.NotFound(CompletionErrors.NotRunning, "The answer is no longer kept. Read the conversation for what was stored.").ToProblem();
            }

            run = kept;
        }
        else
        {
            var started = await completions.StartAsync(new CompletionCommand(workspace.Current.GetValueOrDefault(), assistant, request), aborted).ConfigureAwait(false);
            if (started.IsFailure)
            {
                return started.Error.ToProblem();
            }

            run = started.Value;
        }

        if (!request.Stream)
        {
            // The answer goes on if the client leaves: it was asked for whole.
            var finished = await run.Finished.WaitAsync(aborted).ConfigureAwait(false);
            return finished.IsFailure ? finished.Error.ToProblem() : Results.Ok(finished.Value);
        }

        context.Response.Headers["X-Accel-Buffering"] = "no";
        try
        {
            await EventStreams.WriteAsync(context, run.ReadAsync(after, aborted), options.Value.Heartbeat, aborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            // The client left; the answer is cancelled after the grace period unless it reconnects.
        }

        return Results.Empty;
    }

    private static IResult CancelAsync(string assistantId, CancelCompletionRequest request, CompletionRuns runs, IWorkspaceContext workspace)
    {
        if (workspace.User is not { } user || runs.Find(request.Conversation, AssistantId.Parse(assistantId), user) is not { IsFinished: false } run)
        {
            return Error.NotFound(CompletionErrors.NotRunning, "The conversation is not answering a question.").ToProblem();
        }

        run.Cancel();
        return Results.Accepted();
    }
}
