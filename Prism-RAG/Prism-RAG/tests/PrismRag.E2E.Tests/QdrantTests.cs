using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The whole application model with Qdrant as its search store (<c>PrismRag:AppHost:Search=qdrant</c>): PostgreSQL, Qdrant in
/// a container, the API host and the worker, each with the Qdrant plugin enabled and selected; and the first administrator's
/// one-time code, so that a journey can sign in.
/// </summary>
public sealed class QdrantApplicationFixture : IAsyncLifetime
{
    private static readonly TimeSpan _startTimeout = TimeSpan.FromMinutes(5);

    private DistributedApplication? _application;

    public string BootstrapCode { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public DistributedApplication Application => _application ?? throw new InvalidOperationException("The application model was not started.");

    public async ValueTask InitializeAsync()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(
            typeof(AppHostAssembly),
            ["--PrismRag:AppHost:Web=false", "--PrismRag:AppHost:Search=qdrant", $"--PrismRag:AppHost:BootstrapCode={BootstrapCode}"]);
        _application = await builder.BuildAsync();
        await _application.StartAsync().WaitAsync(_startTimeout);
        foreach (var resource in new[] { "qdrant", "api", "worker" })
        {
            await _application.ResourceNotifications.WaitForResourceHealthyAsync(resource).WaitAsync(_startTimeout);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_application is not null)
        {
            await _application.DisposeAsync();
        }
    }
}

/// <summary>
/// FR-EXT-008: the end-to-end suite with <c>SearchIndex:Provider=qdrant</c>. The hosts are ready with the Qdrant plugin and its
/// health check, and a document uploaded through the public API is parsed by the worker into Qdrant and found by retrieval.
/// </summary>
[Trait("Category", "E2E")]
public sealed class EndToEndOnQdrantTests(QdrantApplicationFixture fixture) : IClassFixture<QdrantApplicationFixture>
{
    private const string Email = "admin@example.com";
    private const string Password = "a long enough passphrase";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_hosts__are_ready_with_the_Qdrant_store()
    {
        using var api = fixture.Application.CreateHttpClient("api");
        using var worker = fixture.Application.CreateHttpClient("worker");

        var apiReady = await api.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);
        var workerReady = await worker.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);
        var info = await api.GetFromJsonAsync<JsonElement>(new Uri("/api/v1/system/info", UriKind.Relative), Cancellation);

        apiReady.StatusCode.Should().Be(HttpStatusCode.OK, "the readiness includes the Qdrant plugin's health check");
        workerReady.StatusCode.Should().Be(HttpStatusCode.OK);
        info.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain("search.qdrant");
    }

    [Fact]
    public async Task A_document_uploaded__is_parsed_into_Qdrant_by_the_worker__and_found_by_retrieval()
    {
        using var client = await AdministratorAsync();
        await SendAsync(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        var dataset = (await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = "Handbook", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" })).GetProperty("id").GetString();
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("Annual leave is twenty-five days a year, booked through the people team.")), "files", "leave.txt");
            using var uploaded = await client.Http.PostAsync(new Uri($"api/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        var waited = Stopwatch.StartNew();
        while (true)
        {
            var documents = await SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents");
            var status = documents.GetProperty("items")[0].GetProperty("status").GetString();
            if (status == "succeeded")
            {
                break;
            }

            status.Should().NotBe("failed", "the document parses");
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(2), "the document is parsed and indexed in time");
            await Task.Delay(500, Cancellation);
        }

        var found = await SendAsync(client, HttpMethod.Post, "api/v1/retrieval", new { question = "How many days of annual leave are there?", datasets = new[] { dataset } });

        found.GetProperty("chunks").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("text").GetString().Should().Contain("twenty-five days");
    }

    private async Task<PrismRagClient> AdministratorAsync()
    {
        var address = fixture.Application.GetEndpoint("api", "http");
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = address, MaxRetries = 0 }))
        {
            try
            {
                await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = fixture.BootstrapCode, Email = Email, Password = Password, DisplayName = "Administrator" }, cancellationToken: Cancellation);
            }
            catch (Microsoft.Kiota.Abstractions.ApiException failure) when (failure.ResponseStatusCode is (int)HttpStatusCode.Conflict or (int)HttpStatusCode.Gone)
            {
                // The administrator exists already.
            }
        }

        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = address, MaxRetries = 0 });
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = Password }, cancellationToken: Cancellation);

        // The personal workspace a request without a workspace acts in is made from the outbox after the bootstrap.
        var waited = Stopwatch.StartNew();
        while ((await SendAsync(client, HttpMethod.Get, "api/v1/workspaces")).GetArrayLength() == 0)
        {
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(1), "the administrator's personal workspace is made");
            await Task.Delay(200, Cancellation);
        }

        return client;
    }

    private static async Task<JsonElement> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {path} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}
