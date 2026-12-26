using System.Net;
using System.Text;
using System.Text.Json;
using Gateway = Prism.Gateway;
using Providers = Prism.Gateway.Providers;

namespace PrismRag.Plugins.Models.RerankHttp.Tests;

/// <summary>The kept HTTP reranking client as Prism Gateway's reranking provider (C2.2).</summary>
[Trait("Category", "Unit")]
public sealed class RerankProviderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rerank__posts_the_dialects_request_with_the_gateways_credential__and_gives_the_scores()
    {
        var transport = new Transport("""{"results":[{"index":1,"relevance_score":0.9},{"index":0,"relevance_score":0.2}]}""");
        var provider = new GatewayRerankProvider();
        var connection = Connection(transport, new Dictionary<string, string> { ["dialect"] = "cohere" }, new Prism.Gateway.Hosting.SecretValue("key-1"));

        var reranker = provider.CreateReranker(connection, new Gateway.ModelDescriptor(new Gateway.ModelRef("cohere", "rerank-v3"), Gateway.ModelKind.Rerank, Gateway.ModelCapabilities.None));
        var response = await reranker.RerankAsync("question", ["a", "b"], 2, Cancellation);

        transport.Request!.RequestUri.Should().Be(new Uri("https://rerank.example/v2/rerank"));
        transport.Request.Headers.Authorization!.Parameter.Should().Be("key-1");
        using var body = JsonDocument.Parse(transport.Body!);
        body.RootElement.GetProperty("model").GetString().Should().Be("rerank-v3");
        body.RootElement.GetProperty("top_n").GetInt32().Should().Be(2);
        response.Results.Select(result => result.Index).Should().BeEquivalentTo([1, 0]);
    }

    [Fact]
    public async Task A_connection_with_a_dialect_the_client_does_not_speak__fails_its_check()
    {
        var provider = new GatewayRerankProvider();

        var check = await provider.CheckAsync(Connection(new Transport("{}"), new Dictionary<string, string> { ["dialect"] = "mystery" }, null), Cancellation);
        var good = await provider.CheckAsync(Connection(new Transport("{}"), new Dictionary<string, string>(), null), Cancellation);

        check.Reachable.Should().BeFalse();
        check.Detail.Should().Contain("mystery");
        good.Reachable.Should().BeTrue();
    }

    [Fact]
    public void The_provider_serves_reranking_only__under_the_clients_id()
    {
        var provider = new GatewayRerankProvider();

        provider.Id.Should().Be(HttpRerankProviderPlugin.ProviderId);
        provider.Kinds.Should().Equal(Gateway.ModelKind.Rerank);
        provider.Schema.Settings.Select(setting => setting.Name).Should().Equal(HttpRerankProviderPlugin.DialectSetting, HttpRerankProviderPlugin.TimeoutSetting);
    }

    private static Providers.ConnectionContext Connection(HttpMessageHandler transport, Dictionary<string, string> settings, Prism.Gateway.Hosting.SecretValue? credential) => new()
    {
        Tenant = "tenant-a",
        Name = "cohere",
        Endpoint = new Uri("https://rerank.example/v2/"),
        Settings = settings,
        Credential = credential,
        Transport = transport,
        Time = TimeProvider.System,
    };

    private sealed class Transport(string answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
