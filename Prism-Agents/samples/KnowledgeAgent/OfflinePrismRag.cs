using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;

/// <summary>Where the sample's Prism-RAG is: the configured one, or the in-process stand-in.</summary>
internal sealed record PrismRagTarget(Uri Endpoint, string Workspace, string UserToken);

/// <summary>A STAND-IN FOR PRISM-RAG, for running the sample with no Prism-RAG: it answers the one route the sample calls,
/// <c>POST /api/v1/retrieval</c>, from two documents in memory, in the shape of Prism-RAG's recorded contract, and refuses a bearer it does
/// not know. It takes the place of the outbound guard's client factory, so it is used only when <c>PrismRag:Endpoint</c> is not configured;
/// a real deployment keeps the guard. The suite's contract tests check the connection against the full contract.</summary>
internal static class OfflinePrismRag
{
    private const string Token = "offline-token-ann";

    public static PrismRagTarget UseWhenNotConfigured(IServiceCollection services, IConfiguration configuration)
    {
        if (configuration["PrismRag:Endpoint"] is { Length: > 0 } endpoint)
        {
            return new PrismRagTarget(new Uri(endpoint), configuration["PrismRag:Workspace"] ?? "default", configuration["PrismRag:UserToken"] ?? string.Empty);
        }

        services.AddSingleton<IGuardedHttpClientFactory>(new Factory());
        return new PrismRagTarget(new Uri("https://prism-rag.offline.invalid"), "ws-offline", Token);
    }

    private sealed class Factory : IGuardedHttpClientFactory
    {
        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose) => new(new Handler(), disposeHandler: true);
    }

    private sealed class Handler : HttpMessageHandler
    {
        private static readonly (string Id, string Document, string Name, int Page, string Text, double Score)[] Chunks =
        [
            ("c-refund-1", "doc-refunds", "Refund policy.pdf", 2, "Refunds are paid within 30 days of the return.", 0.91),
            ("c-refund-2", "doc-refunds", "Refund policy.pdf", 3, "A gift is refunded as store credit.", 0.74),
        ];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/retrieval")
            {
                return Problem(HttpStatusCode.NotFound, "route.not_found");
            }

            if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: Token })
            {
                return Problem(HttpStatusCode.Unauthorized, "auth.unauthenticated");
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var datasets = body["datasets"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();
            var chunks = datasets.Contains("policies") ? Chunks : [];
            var response = new JsonObject
            {
                ["chunks"] = new JsonArray([.. chunks.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id, ["kind"] = "text", ["text"] = c.Text, ["highlightedText"] = null, ["document"] = c.Document, ["documentName"] = c.Name,
                    ["dataset"] = "policies", ["pages"] = new JsonArray(c.Page), ["positions"] = null, ["imageRef"] = null, ["headingPath"] = new JsonArray(),
                    ["metadata"] = null, ["sourceUrl"] = null, ["relevance"] = c.Score, ["keywordSimilarity"] = c.Score, ["semanticSimilarity"] = c.Score,
                    ["featureBoost"] = 0.0,
                })]),
                ["documents"] = new JsonArray(),
                ["total"] = chunks.Length,
                ["trace"] = null,
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString(), Encoding.UTF8, "application/json") };
        }

        private static HttpResponseMessage Problem(HttpStatusCode status, string code) => new(status)
        {
            Content = new StringContent(new JsonObject { ["title"] = "Refused.", ["status"] = (int)status, ["code"] = code }.ToJsonString(), Encoding.UTF8, "application/problem+json"),
        };
    }
}
