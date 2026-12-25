using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Operate.Inbox;

/// <summary>The inbox routes of a workspace (design 08, section 2.5; L09, section 3.4).</summary>
public sealed class InboxEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var inbox = endpoints.MapWorkspaceGroup("inbox", "Inbox");
        inbox.MapGet("/", async (InboxService service, int? limit, CancellationToken ct) => (await service.ListAsync(limit ?? 100, ct)).ToHttpResult())
            .WithName("ListInbox").WithSummary("What waits for a person in the workspace.")
            .Produces<InboxPage>().ProducesProblem(StatusCodes.Status403Forbidden);
        inbox.MapPost("/{id}/decision", async (InboxService service, string id, [FromBody] DecisionBody? body, CancellationToken ct) =>
                (await service.DecideAsync(id, body, ct)).ToHttpResult())
            .WithName("DecideInboxItem").WithSummary("Decides an approval, once.")
            .Produces<InboxItemView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        inbox.MapPost("/{id}/answer", async (InboxService service, string id, [FromBody] InboxAnswerBody? body, CancellationToken ct) =>
                (await service.AnswerAsync(id, body, ct)).ToHttpResult())
            .WithName("AnswerInboxItem").WithSummary("Answers a question, once.")
            .Produces<InboxItemView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
    }
}
