using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.AI.Canvas;
using PrismRag.Client;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>Every pipeline is the test pipeline of one behaviour, whatever the dataset's template.</summary>
internal sealed class FixedPipelines(string behaviour) : IPipelineCatalog
{
    public string RefFor(EffectiveConfiguration configuration) => "test:" + behaviour;

    public CanvasDocument? Resolve(EffectiveConfiguration configuration) => TestPipelines.ForTemplate(behaviour);
}

/// <summary>
/// The API host on a test server with an owner, a team workspace with the scripted provider's embedding model as its
/// default, and a dataset. With <c>runsJobs</c> it also has the ingestion role, serves the queue and runs the test
/// pipeline of the behaviour given, with the stub stage nodes.
/// </summary>
internal sealed class IngestionApiHost : IAsyncDisposable
{
    public const string Email = "ingestion-owner@example.com";

    private IngestionApiHost(ApiTestHost host, StageLog log)
    {
        Host = host;
        Log = log;
    }

    public ApiTestHost Host { get; }

    public StageLog Log { get; }

    public string Team { get; private set; } = string.Empty;

    public string Dataset { get; private set; } = string.Empty;

    public static async Task<IngestionApiHost> StartAsync(bool runsJobs = false, string behaviour = "ok")
    {
        var log = new StageLog();
        var settings = new Dictionary<string, string?>();
        if (runsJobs)
        {
            settings["PrismRag:Host:Roles"] = "ingestion";
            settings["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2";
        }

        var server = await IngestionServer.ServerAsync();
        var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = settings,
            Configure = builder =>
            {
                builder.Services.Replace(ServiceDescriptor.Singleton<IPipelineCatalog>(new FixedPipelines(behaviour)));
                builder.Services.RemoveAll<PrismRag.Abstractions.Agents.IWorkflowNodeFactory>();
                foreach (var factory in TestPipelines.Factories(log))
                {
                    builder.Services.AddSingleton(factory);
                }
            },
        }, TestContext.Current.CancellationToken);
        var api = new IngestionApiHost(host, log);
        await api.SetUpAsync();
        return api;
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> OwnerAsync()
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = Team;
        return client;
    }

    /// <summary>Uploads files to the dataset and answers their document ids.</summary>
    public async Task<List<string>> UploadAsync(PrismRagClient client, int count, bool autoParse = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var body = new MultipartFormDataContent();
        for (var index = 0; index < count; index++)
        {
            body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"document {index} {Guid.CreateVersion7():N}")), "files", $"file-{index}.txt");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{Dataset}/documents{(autoParse ? "?autoParse=true" : string.Empty)}", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return [.. JsonDocument.Parse(text).RootElement.EnumerateArray().Select(document => document.GetProperty("id").GetString()!)];
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private async Task SetUpAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = Connect();
        await owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Ingestion team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        var (status, dataset) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Ingested", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        status.Should().Be(HttpStatusCode.Created, dataset.ToString());
        Dataset = dataset.GetProperty("id").GetString()!;
    }
}
