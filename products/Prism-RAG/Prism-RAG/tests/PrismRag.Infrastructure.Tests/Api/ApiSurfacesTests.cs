using Microsoft.AspNetCore.Http;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Infrastructure.Tests.Api;

/// <summary>
/// The request limits, the rate limits, the no-store header and the database's readiness apply to the API's surfaces as
/// they are since C6.6: the REST API under <c>/rag</c>, its older root <c>/api</c>, and MCP. Until C7 they were keyed on
/// <c>/api</c> and <c>/openai</c>, so that the routes under <c>/rag/v1</c> escaped them.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ApiSurfacesTests
{
    [Theory]
    [InlineData("/rag/v1/datasets", true)]
    [InlineData("/RAG/v1/retrieval", true)]
    [InlineData("/api/v1/datasets", true)]
    [InlineData("/mcp", true)]
    [InlineData("/healthz", false)]
    [InlineData("/scalar", false)]
    [InlineData("/openapi/v1.json", false)]
    [InlineData("/ragged", false)]
    public void A_path_is_on_a_surface__by_whole_segments(string path, bool included)
    {
        ApiSurfaces.Includes(new PathString(path)).Should().Be(included);
        RateLimitingMiddleware.IsLimited(new PathString(path)).Should().Be(included, "the rate limits apply to the same surfaces");
    }
}
