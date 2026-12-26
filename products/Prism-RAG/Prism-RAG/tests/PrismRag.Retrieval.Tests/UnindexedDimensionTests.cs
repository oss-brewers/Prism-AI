using System.Net;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Retrieval.Tests;

/// <summary>
/// A retrieval over a dataset whose embedding dimension nothing has been indexed in yet (D-R1-02, threat-model review F18):
/// the search store has no collection for it, and the retrieval answers an empty result, not a server error. The host runs
/// the PostgreSQL search store on a database of its own, where no collection exists until a document is indexed.
/// </summary>
[Trait("Category", "Component")]
[Collection(RetrievalDatabaseCollection.Name)]
public sealed class UnindexedDimensionTests(PostgresFixture server)
{
    private const string Email = "unindexed-owner@example.com";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retrieval__over_a_dataset_of_a_dimension_never_indexed__answers_200_with_no_chunks()
    {
        await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            PostgresSearch = true,
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:1"] = "analysis.standard" },
            Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
        }, Cancellation);
        using (var anonymous = Connect(host))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: Cancellation);
        }

        using var owner = Connect(host);
        await owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        owner.Workspace = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Unindexed team" }, cancellationToken: Cancellation))!.Id!;
        await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        var (created, dataset) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Empty", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        created.Should().Be(HttpStatusCode.Created, dataset.ToString());

        var (status, body) = await RetrievalApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new
        {
            question = "How long is annual leave?",
            datasets = new[] { dataset.GetProperty("id").GetString() },
            settings = new { similarityThreshold = 0.0 },
            includeTrace = true,
        });

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("chunks").GetArrayLength().Should().Be(0);
    }

    private static PrismRagClient Connect(ApiTestHost host) =>
        PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0 });
}
