using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.RerankHttp.Tests;

/// <summary>Plain clients from the HTTP client factory, for the scripted server.</summary>
internal sealed class PlainHttpClients : IProviderHttpClientFactory, IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

    public HttpClient CreateClient(ProviderInstance instance, DelegatingHandler? outermost = null) => _services.GetRequiredService<IHttpClientFactory>().CreateClient();

    public void Dispose() => _services.Dispose();
}

/// <summary>A scripted rerank API in one dialect: the plugin, an instance of it, and the wire of the kit.</summary>
public sealed class RerankScript : IDisposable, IRerankWire
{
    private readonly PlainHttpClients _clients = new();

    public RerankScript(RerankDialect dialect, bool withKey = true)
    {
        Dialect = dialect;
        Plugin = new HttpRerankProviderPlugin(Secrets, _clients);
        Instance = new ProviderInstance
        {
            Id = $"rerank-{dialect}",
            ProviderId = HttpRerankProviderPlugin.ProviderId,
            Endpoint = new Uri(Server.Address, "/v1/"),
            Settings = new Dictionary<string, string> { [HttpRerankProviderPlugin.DialectSetting] = Name(dialect) },
            Credential = withKey ? Secrets.StoreAsync(SecretScope.Platform, "rerank-key", "rerank-secret", CancellationToken.None).GetAwaiter().GetResult() : null,
        };
    }

    public RerankDialect Dialect { get; }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public HttpRerankProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    public ModelDescriptor Model { get; } = new("rerank-test", ModelCapabilities.Rerank);

    public const string Path = "/v1/rerank";

    public static string Name(RerankDialect dialect) => dialect switch
    {
        RerankDialect.Jina => "jina",
        RerankDialect.Voyage => "voyage",
        RerankDialect.Tei => "tei",
        _ => "cohere",
    };

    public IReadOnlyList<WireRerankRequest> Requests => [.. Server.Requests.Where(request => request.Path == Path).Select(Read)];

    public void Reset() => Server.Reset();

    public void Scores(IReadOnlyList<double> scores, bool reversed = false)
    {
        var items = scores.Select((score, index) => (score, index)).ToList();
        if (reversed)
        {
            items.Reverse();
        }

        var field = Dialect == RerankDialect.Tei ? "score" : "relevance_score";
        var list = new JsonArray([.. items.Select(item => (JsonNode?)new JsonObject { ["index"] = item.index, [field] = item.score })]);
        JsonNode body = Dialect switch
        {
            RerankDialect.Tei => list,
            RerankDialect.Voyage => new JsonObject { ["object"] = "list", ["data"] = list, ["model"] = Model.Name },
            _ => new JsonObject { ["id"] = "r1", ["results"] = list },
        };
        Server.Enqueue(Path, new ScriptedHttpResponse(200, body.ToJsonString()));
    }

    public void Error(int status, TimeSpan? retryAfter = null) =>
        Server.Enqueue(Path, new ScriptedHttpResponse(status, """{"message":"scripted failure"}""")
        {
            Headers = retryAfter is { } delay ? new Dictionary<string, string> { ["Retry-After"] = ((int)delay.TotalSeconds).ToString(CultureInfo.InvariantCulture) } : new Dictionary<string, string>(),
        });

    private WireRerankRequest Read(ScriptedHttpRequest request)
    {
        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        var documents = root.GetProperty(Dialect == RerankDialect.Tei ? "texts" : "documents").EnumerateArray().Select(item => item.GetString()!).ToList();
        int? top = root.TryGetProperty(Dialect == RerankDialect.Voyage ? "top_k" : "top_n", out var value) ? value.GetInt32() : null;
        return new WireRerankRequest(root.GetProperty("query").GetString()!, documents, top);
    }

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
        _clients.Dispose();
    }
}

public abstract class RerankFixture(RerankDialect dialect) : RerankModelFixture
{
    private readonly RerankScript _script = new(dialect);

    public override IRerankModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => _script.Model;

    public override IRerankWire Wire => _script;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        GC.SuppressFinalize(this);
        return base.DisposeAsync();
    }
}

public sealed class CohereFixture() : RerankFixture(RerankDialect.Cohere);

public sealed class JinaFixture() : RerankFixture(RerankDialect.Jina);

public sealed class VoyageFixture() : RerankFixture(RerankDialect.Voyage);

public sealed class TeiFixture() : RerankFixture(RerankDialect.Tei);

[Trait("Category", "Conformance")]
public sealed class CohereRerankConformance(CohereFixture fixture) : RerankModelConformanceTests<CohereFixture>(fixture), IClassFixture<CohereFixture>;

[Trait("Category", "Conformance")]
public sealed class JinaRerankConformance(JinaFixture fixture) : RerankModelConformanceTests<JinaFixture>(fixture), IClassFixture<JinaFixture>;

[Trait("Category", "Conformance")]
public sealed class VoyageRerankConformance(VoyageFixture fixture) : RerankModelConformanceTests<VoyageFixture>(fixture), IClassFixture<VoyageFixture>;

[Trait("Category", "Conformance")]
public sealed class TeiRerankConformance(TeiFixture fixture) : RerankModelConformanceTests<TeiFixture>(fixture), IClassFixture<TeiFixture>;

[Trait("Category", "Unit")]
public sealed class HttpRerankProviderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_request__carries_the_model_the_key_and_the_limits_of_its_dialect()
    {
        using var cohere = new RerankScript(RerankDialect.Cohere);
        using var tei = new RerankScript(RerankDialect.Tei, withKey: false);
        cohere.Scores([0.5, 0.4]);
        tei.Scores([0.5]);

        await cohere.Plugin.CreateReranker(cohere.Instance, cohere.Model).RerankAsync("q", ["abcdefghij", "short"], new RerankOptions { TopN = 1, MaximumDocumentTokens = 2 }, Cancellation);
        await tei.Plugin.CreateReranker(tei.Instance, tei.Model).RerankAsync("q", ["text"], cancellationToken: Cancellation);

        var sent = cohere.Server.Requests.Single(request => request.Path == RerankScript.Path);
        using (var body = JsonDocument.Parse(sent.Body))
        {
            body.RootElement.GetProperty("model").GetString().Should().Be("rerank-test");
            body.RootElement.GetProperty("top_n").GetInt32().Should().Be(1);
        }

        sent.Headers["Authorization"].Should().Be("Bearer rerank-secret");
        cohere.Requests.Single().Documents.Should().Equal("abcdefgh", "short");
        var teiSent = tei.Server.Requests.Single(request => request.Path == RerankScript.Path);
        teiSent.Headers.Should().NotContainKey("Authorization");
        teiSent.Body.Should().Contain("\"truncate\":true").And.NotContain("\"model\"");
    }

    [Fact]
    public async Task The_instance__is_checked__lists_no_models__and_an_unknown_dialect_fails_for_good()
    {
        using var script = new RerankScript(RerankDialect.Jina);
        var unknown = script.Instance with { Settings = new Dictionary<string, string> { [HttpRerankProviderPlugin.DialectSetting] = "other" } };

        (await script.Plugin.CheckConnectionAsync(script.Instance, Cancellation)).Succeeded.Should().BeTrue();
        (await script.Plugin.CheckConnectionAsync(script.Instance with { Endpoint = null }, Cancellation)).Succeeded.Should().BeFalse();
        (await script.Plugin.CheckConnectionAsync(unknown, Cancellation)).Message.Should().Contain("other");
        var listing = () => script.Plugin.ListModelsAsync(script.Instance, Cancellation);
        await listing.Should().ThrowAsync<NotSupportedException>();
        var creating = () => script.Plugin.CreateReranker(script.Instance with { Endpoint = null }, script.Model);
        creating.Should().Throw<PermanentPortException>();
        HttpRerankProviderPlugin.DialectOf(script.Instance with { Settings = new Dictionary<string, string>() }).Should().Be(RerankDialect.Cohere);
        script.Plugin.Descriptor.Capabilities.Should().Be(ModelCapabilities.Rerank);
    }

    [Fact]
    public async Task An_answer_not_of_the_dialect__fails_for_good__and_an_index_outside_the_documents_is_left_out()
    {
        using var script = new RerankScript(RerankDialect.Cohere);
        script.Server.Enqueue(RerankScript.Path, new ScriptedHttpResponse(200, """{"data":[]}"""));
        script.Server.Enqueue(RerankScript.Path, new ScriptedHttpResponse(200, """{"results":[{"index":0,"relevance_score":0.3},{"index":7,"relevance_score":0.9}]}"""));
        var reranker = script.Plugin.CreateReranker(script.Instance, script.Model);

        var wrong = () => reranker.RerankAsync("q", ["a"], cancellationToken: Cancellation);
        await wrong.Should().ThrowAsync<PermanentPortException>();
        (await reranker.RerankAsync("q", ["a"], cancellationToken: Cancellation)).Should().Equal(new RerankScore(0, 0.3));
        HttpReranker.Normalise([new RerankScore(0, 0.0), new RerankScore(1, 1.0)]).Should().Equal(new RerankScore(0, 0.0), new RerankScore(1, 1.0));
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached__is_a_transient_failure()
    {
        using var script = new RerankScript(RerankDialect.Voyage);
        var gone = script.Instance with { Endpoint = new Uri("http://127.0.0.1:9/") };

        var calling = () => script.Plugin.CreateReranker(gone, script.Model).RerankAsync("q", ["a"], cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<TransientPortException>();
    }
}
