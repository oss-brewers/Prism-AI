using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Retrieval.Tests;

[CollectionDefinition(Name)]
public sealed class RetrievalDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Retrieval database";
}

/// <summary>
/// The API host on a test server with the standard text analyser, a team workspace whose default embedding model is the
/// scripted provider's, a dataset of it, and chunks of that dataset in the host's in-memory search store.
/// </summary>
public sealed class RetrievalApiHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "retrieval-owner@example.com";

    private const int Dimensions = 64;

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public string Team { get; private set; } = string.Empty;

    public string Dataset { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?> { ["PrismRag:Plugins:Load:Enabled:1"] = "analysis.standard" },
            Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
        }, TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await OwnerAsync(workspace: null);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Retrieval team" }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;
        owner.Workspace = Team;
        var model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";
        await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model });
        var (_, dataset) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Handbook" });
        Dataset = dataset.GetProperty("id").GetString()!;

        var search = Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), TestContext.Current.CancellationToken);
        using var embeddings = new HashEmbeddingGenerator(Dimensions);
        IndexRecord Chunk(string id, string text) => new()
        {
            Id = id,
            Workspace = WorkspaceId.Parse(Team),
            Dataset = DatasetId.Parse(Dataset),
            Document = DocumentId.New(),
            Generation = 1,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Text] = text, [IndexFields.Kind] = "text", [IndexFields.Available] = true },
            Vector = embeddings.Embed(text),
        };
        await search.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(
            [Chunk("leave", "Annual leave is twenty-five days."), Chunk("travel", "Travel is booked through the desk.")],
            TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> OwnerAsync(string? workspace)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}

/// <summary>The retrieval route (WP-4.4, FR-RET-020): the ranges of design 06 §1.1, the scope of a key, and not-found semantics.</summary>
[Trait("Category", "Component")]
[Collection(RetrievalDatabaseCollection.Name)]
public sealed class RetrievalEndpointTests(RetrievalApiHost fixture) : IClassFixture<RetrievalApiHost>
{
    private object Request(object? settings = null, string? dataset = null) =>
        new { question = "How long is annual leave?", datasets = new[] { dataset ?? fixture.Dataset }, settings = settings ?? new { similarityThreshold = 0.0 }, includeTrace = true };

    [Fact]
    public async Task A_valid_request__answers_ranked_chunks_with_their_scores__and_the_trace()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", Request());

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        var first = body.GetProperty("chunks")[0];
        first.GetProperty("id").GetString().Should().Be("leave");
        first.GetProperty("relevance").GetDouble().Should().BePositive();
        first.GetProperty("keywordSimilarity").GetDouble().Should().BePositive();
        first.GetProperty("highlightedText").GetString().Should().Contain("<em>");
        body.GetProperty("trace").GetProperty("steps").GetArrayLength().Should().Be(14, "the built-in steps, the document access lists of slot 150 among them");
    }

    [Theory]
    [InlineData("similarityThreshold", 1.5)]
    [InlineData("keywordWeight", -0.5)]
    [InlineData("rerankCandidates", 2000)]
    public async Task A_setting_out_of_its_range__is_400_naming_the_field(string field, double value)
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", Request(new Dictionary<string, object> { [field] = value }));

        status.Should().Be(HttpStatusCode.BadRequest, body.ToString());
        body.GetProperty("code").GetString().Should().Be("retrieval.invalid");
        body.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(body.ToString());
    }

    [Fact]
    public async Task Top_N_greater_than_the_rerank_candidates__is_400()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", Request(new { topN = 20, rerankCandidates = 10 }));

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errors").TryGetProperty("topN", out _).Should().BeTrue(body.ToString());
    }

    [Fact]
    public async Task A_key_without_datasets_read__is_403()
    {
        using var owner = await fixture.OwnerAsync(fixture.Team);
        var (created, key) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "chat only", scopes = new[] { "chat:use" } });
        created.Should().Be(HttpStatusCode.Created, key.ToString());
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, Transport = fixture.Host.CreateHandler(), MaxRetries = 0, ApiKey = key.GetProperty("secret").GetString(), Workspace = fixture.Team });

        var (status, _) = await RetrievalApiHost.SendAsync(client, HttpMethod.Post, "api/v1/retrieval", Request());

        status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_dataset_of_another_workspace__is_404()
    {
        using var owner = await fixture.OwnerAsync(workspace: null);

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", Request());

        status.Should().Be(HttpStatusCode.NotFound, "the dataset is the team's, and the request acts in the owner's personal workspace");
        body.GetProperty("code").GetString().Should().Be("dataset.not_found");
    }
}
