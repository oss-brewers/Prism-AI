using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Inbox;

/// <summary>The inbox routes of a workspace (design 08, section 2.5; L09, section 3.4).</summary>
public sealed class InboxEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var inbox = endpoints.MapWorkspaceGroup("inbox", "Inbox");
        inbox.MapGet("/", async (InboxService service, IEnumerable<Publishing.IPendingChanges> changes, int? limit, string? cursor, CancellationToken ct) =>
                (await service.ListAsync(limit ?? 100, ct, changes, cursor)).ToHttpResult())
            .WithName("ListInbox").WithSummary("What waits for a person in the workspace, in one order across its queues.")
            .Produces<InboxPage>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        inbox.MapGet("/events", EventsAsync)
            .WithName("InboxEvents").WithSummary("Items arriving in the inbox and leaving it, as server-sent events.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status403Forbidden);
        inbox.MapPost("/{id}/decision", async (InboxService service, IEnumerable<Publishing.IPendingChanges> changes, string id, [FromBody] DecisionBody? body, CancellationToken ct) =>
                (await service.DecideAsync(id, body, ct, changes)).ToHttpResult())
            .WithName("DecideInboxItem").WithSummary("Decides an approval, or one of Studio's pending changes, once.")
            .Produces<InboxItemView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        inbox.MapPost("/{id}/answer", async (InboxService service, string id, [FromBody] InboxAnswerBody? body, CancellationToken ct) =>
                (await service.AnswerAsync(id, body, ct)).ToHttpResult())
            .WithName("AnswerInboxItem").WithSummary("Answers a question, once.")
            .Produces<InboxItemView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }

    // The stream of the workspace's inbox (L09, section 5): inbox.added and inbox.removed, fed by the followers and the decisions on this host.
    private static async Task EventsAsync(InboxEvents events, IWorkspaceContext workspace, HttpContext http, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        if (workspace.IsKey || principal.Kind != PrincipalKind.User)
        {
            await StudioErrors.Create(StudioErrors.AuthForbidden, "The inbox is for people: a key cannot read it.").ToProblem().ExecuteAsync(http);
            return;
        }

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-transform";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var (reader, subscription) = events.Subscribe(principal.Workspace);
        using (subscription)
        {
            await response.WriteAsync(": open\n\n", ct);
            await response.Body.FlushAsync(ct);
            try
            {
                while (await reader.WaitToReadAsync(ct))
                {
                    while (reader.TryRead(out var item))
                    {
                        await response.WriteAsync($"event: {item.Type}\ndata: {JsonSerializer.Serialize(item.Data, Web)}\n\n", ct);
                        await response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The person closed the inbox.
            }
        }
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}
