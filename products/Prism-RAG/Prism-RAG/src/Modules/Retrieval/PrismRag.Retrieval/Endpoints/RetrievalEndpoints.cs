using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Infrastructure.Api;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Retrieval.Endpoints;

/// <summary>
/// The Retrieval module's route (FR-RET-020): a retrieval over datasets of the workspace the request acts in, with the
/// settings of design document 06, section 1.1, checked against their ranges, and the trace on request. Every member who
/// may read datasets may retrieve from them; a dataset the caller cannot see is not found.
/// </summary>
internal sealed class RetrievalEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to retrieve: reading the datasets.</summary>
    public const string ReadScope = "datasets:read";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var retrieval = endpoints.MapApiGroup("retrieval", "Retrieval").Protected();
        retrieval.MapPost("/", RetrieveAsync).WithName("Retrieve").Produces<RetrievalResponse>().RequirePermission(Permission.Read, ReadScope).InClass(EndpointClass.Inference);
    }

    private static async Task<IResult> RetrieveAsync(RetrievalRequest request, IRetrievalService retrieval, HttpContext context) =>
        (await retrieval.RetrieveAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
