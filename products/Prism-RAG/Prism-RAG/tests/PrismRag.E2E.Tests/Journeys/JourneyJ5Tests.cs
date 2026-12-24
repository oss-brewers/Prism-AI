using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Connectors.Web;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J5 (product document 04): knowledge kept current from another system. A source is connected with a key and
/// tested; it is linked to a dataset; the first sync loads everything and the documents are ingested; after a change at
/// the source, a sync brings only that change; an item deleted at the source goes at the next prune; a sync fails when
/// the source refuses the key, the log says why, the key is replaced and the sync resumed; and a retrieved passage links
/// back to its item at the source. The connector is the real REST plugin, reading an HTTP server of the test's own.
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ5Tests : IAsyncLifetime
{
    private const string Email = "dana@example.com";

    private readonly PostgresFixture _server = new();
    private readonly SourceSystem _source = new();
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _source.StartAsync();
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
                {
                    ["PrismRag:Host:Roles"] = "ingestion",
                    ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["PrismRag:Jobs:Queues:connectors:Concurrency"] = "1",
                    ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["PrismRag:Plugins:Load:Enabled:9"] = RestApiPlugin.PluginId,
                    ["PrismRag:Http:Outbound:AllowPrivateNetworks"] = "true",
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(RestApiPlugin).Assembly],
            },
            Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
        await _source.DisposeAsync();
    }

    [Fact]
    public async Task Connect__link__load__sync_a_change__prune_a_deletion__fail_and_resume__and_cite_the_source()
    {
        var host = _host!;
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0 });
        await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Dana" }, cancellationToken: Cancellation);
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        (await SendAsync(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        var (_, dataset) = await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = "Policies", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        var datasetId = dataset.GetProperty("id").GetString()!;
        _source.Put("leave", "Annual leave is twenty-five days a year.");
        _source.Put("travel", "Travel is booked through the travel desk.");
        _source.Put("expenses", "Expenses are claimed within thirty days.");
        _source.Put("security", "Badges are worn on site at all times.");

        // Connect and test.
        var settings = new
        {
            listUrl = $"{_source.Address}api/items",
            itemsPath = "items",
            idField = "id",
            updatedField = "updated",
            titleField = "title",
            contentField = "body",
            itemUrl = $"{_source.Address}policies/{{id}}",
            apiKeyHeader = "X-Api-Key",
        };
        var (created, source) = await SendAsync(client, HttpMethod.Post, "api/v1/data-sources", new { name = "Policy portal", connectorId = "rest", settings, credential = new { method = "api_key", secret = SourceSystem.Key } });
        created.Should().Be(HttpStatusCode.Created, source.ToString());
        var sourceId = source.GetProperty("id").GetString()!;
        (await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}:test")).Body.GetProperty("valid").GetBoolean().Should().BeTrue();

        // Link, and the first sync loads everything.
        var (_, link) = await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}/links", new { dataset = datasetId, schedule = "30m" });
        var linkId = link.GetProperty("id").GetString()!;
        var first = (await RunsAsync(client, sourceId, 1, Newest("sync", "succeeded")))[0];
        first.GetProperty("counters").GetProperty("added").GetInt32().Should().Be(4);
        await IngestedAsync(client, datasetId, 4);

        // A change at the source: the next sync brings only it.
        _source.Put("travel", "Travel is booked through the new travel portal.");
        await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}/links/{linkId}:sync");
        var second = (await RunsAsync(client, sourceId, 2, Newest("sync", "succeeded")))[0];
        (second.GetProperty("counters").GetProperty("updated").GetInt32(), second.GetProperty("counters").GetProperty("skipped").GetInt32()).Should().Be((1, 3));

        // A deletion at the source goes at the next prune (a quarter of the link's items, under the share that asks first).
        _source.Delete("expenses");
        await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}/links/{linkId}:prune");
        var runs = await RunsAsync(client, sourceId, 3, Newest("prune", "succeeded"));
        var prune = runs[0];
        prune.GetProperty("counters").GetProperty("removed").GetInt32().Should().Be(1, $"the prune removes the deleted item; the runs were: {string.Join(", ", runs)}");
        var (_, documents) = await SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{datasetId}/documents");
        documents.GetProperty("items").GetArrayLength().Should().Be(3);

        // The source refuses the key: the sync fails, the log says why, the key is replaced, and the sync resumes.
        _source.RotateKey("a key given later");
        _source.Put("leave", "Annual leave is twenty-six days a year.");
        await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}/links/{linkId}:sync");
        var failed = (await RunsAsync(client, sourceId, 4, Newest("sync", "failed")))[0];
        failed.GetProperty("status").GetString().Should().Be("failed");
        failed.GetProperty("error").GetString().Should().Contain("refused the credential");
        (await SendAsync(client, HttpMethod.Get, $"api/v1/data-sources/{sourceId}")).Body.GetProperty("status").GetString().Should().Be("needs_authorization");
        var (replaced, renewed) = await SendAsync(client, HttpMethod.Put, $"api/v1/data-sources/{sourceId}", new { name = "Policy portal", connectorId = "rest", settings, credential = new { method = "api_key", secret = "a key given later" } });
        replaced.Should().Be(HttpStatusCode.OK, renewed.ToString());
        renewed.GetProperty("status").GetString().Should().Be("active");
        await SendAsync(client, HttpMethod.Post, $"api/v1/data-sources/{sourceId}/links/{linkId}:resume");
        var resumed = (await RunsAsync(client, sourceId, 5, Newest("sync", "succeeded")))[0];
        (resumed.GetProperty("status").GetString(), resumed.GetProperty("counters").GetProperty("updated").GetInt32()).Should().Be(("succeeded", 1));

        // A retrieved passage links back to its item at the source.
        await IngestedAsync(client, datasetId, 3);
        var (searched, found) = await SendAsync(client, HttpMethod.Post, "api/v1/retrieval", new { question = "How many days of annual leave?", datasets = new[] { datasetId } });
        searched.Should().Be(HttpStatusCode.OK, found.ToString());
        found.GetProperty("chunks").EnumerateArray().Should().Contain(chunk => chunk.GetProperty("sourceUrl").GetString() == $"{_source.Address}policies/leave");
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    // The newest run is of the kind and in the state given. A run that failed on what may pass is followed by the job's retry
    // a few seconds later, so the first moment no run is running is not always the end of what was asked (D-R1-55).
    private static Func<List<JsonElement>, bool> Newest(string kind, string status) =>
        runs => runs[0].GetProperty("kind").GetString() == kind && runs[0].GetProperty("status").GetString() == status;

    private static async Task<List<JsonElement>> RunsAsync(PrismRagClient client, string source, int finished, Func<List<JsonElement>, bool>? settled = null)
    {
        var until = TimeProvider.System.GetUtcNow().AddMinutes(2);
        while (true)
        {
            var (_, runs) = await SendAsync(client, HttpMethod.Get, $"api/v1/data-sources/{source}/runs");
            var list = runs.EnumerateArray().ToList();
            if (list.Count >= finished && list.All(run => run.GetProperty("status").GetString() != "running") && (settled is null || settled(list)))
            {
                return list;
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"{finished} runs finish: {runs}");
            await Task.Delay(200, Cancellation);
        }
    }

    private static async Task IngestedAsync(PrismRagClient client, string dataset, int count)
    {
        var until = TimeProvider.System.GetUtcNow().AddMinutes(2);
        while (true)
        {
            var (_, documents) = await SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents");
            var items = documents.GetProperty("items").EnumerateArray().ToList();
            if (items.Count == count && items.All(item => item.GetProperty("status").GetString() == "succeeded"))
            {
                return;
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"the documents are ingested: {documents}");
            await Task.Delay(200, Cancellation);
        }
    }

    /// <summary>The other system: a JSON API of policies on a port of its own, which asks for a key.</summary>
    private sealed class SourceSystem : IAsyncDisposable
    {
        public const string Key = "key-of-the-portal";

        private readonly ConcurrentDictionary<string, (string Body, DateTimeOffset Updated)> _items = new(StringComparer.Ordinal);
        private WebApplication? _app;
        private string _key = Key;

        public Uri Address { get; private set; } = new("http://127.0.0.1/");

        public void Put(string id, string body) => _items[id] = (body, TimeProvider.System.GetUtcNow());

        public void Delete(string id) => _items.TryRemove(id, out _);

        public void RotateKey(string key) => _key = key;

        public async Task StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.MapGet("/api/items", (HttpContext context) =>
                context.Request.Headers["X-Api-Key"] != _key
                    ? Results.StatusCode(StatusCodes.Status401Unauthorized)
                    : Results.Json(new
                    {
                        items = _items.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => new
                        {
                            id = item.Key,
                            title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(item.Key),
                            body = item.Value.Body,
                            updated = item.Value.Updated.ToString("O", CultureInfo.InvariantCulture),
                        }),
                    }));
            await _app.StartAsync();
            Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/");
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }
        }
    }
}
