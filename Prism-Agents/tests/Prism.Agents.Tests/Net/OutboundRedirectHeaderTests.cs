using System.Net;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-9.4, the security review's finding R-9 (T4, T6): a redirect that changes the request's origin carries only the headers that hold
/// nothing of the caller, so that a key sent in a header of its own (an MCP server's <c>X-API-Key</c>, a session id) never reaches another
/// origin; within the origin every header is kept.</summary>
[Trait("Category", "Security")]
public sealed class OutboundRedirectHeaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_key_in_a_header_of_its_own_does_not_follow_a_redirect_to_another_origin()
    {
        var seen = new List<string[]>();
        HttpResponseMessage Record(HttpRequestMessage request, HttpResponseMessage answer)
        {
            seen.Add([.. request.Headers.Select(h => h.Key)]);
            return answer;
        }

        var inner = new ScriptedHandler(
            r => Record(r, new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri("/same", UriKind.Relative) } }),
            r => Record(r, new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri("https://other.example/") } }),
            r => Record(r, new HttpResponseMessage(HttpStatusCode.OK)));
        using var invoker = new HttpMessageInvoker(new OutboundRequestHandler(new OutboundGuard(new OutboundHttpOptions())) { InnerHandler = inner });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.org/mcp") { Content = new StringContent("{}") };
        request.Headers.TryAddWithoutValidation("X-API-Key", "fixture-secret-0f3a");
        request.Headers.TryAddWithoutValidation("Mcp-Session-Id", "session-1");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", "prism-agents");

        using var _ = await invoker.SendAsync(request, Ct);

        seen[1].Should().Contain(["X-API-Key", "Mcp-Session-Id", "Accept", "User-Agent"], "within the origin every header is kept");
        seen[2].Should().BeEquivalentTo(["Accept", "User-Agent"], "another origin gets nothing of the caller's");
    }
}
