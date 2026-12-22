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
/// The provider matrix of WP-9.6: the whole application model on each combination of {PostgreSQL, Qdrant} search, {file
/// system, S3} storage and {PostgreSQL, NATS} queue, each passing the ingest-and-ask journey: a document uploaded through
/// the public API is stored, parsed by the worker and found by retrieval. One combination of the new providers, with the
/// Valkey cache, runs in every end-to-end run; the others run in the nightly matrix (<c>PRISMRAG_E2E_MATRIX=1</c>), as the
/// all-default one is the rest of the suite.
/// </summary>
[Trait("Category", "E2E")]
public sealed class ProviderMatrixE2E
{
    private const string Email = "admin@example.com";
    private const string Password = "a long enough passphrase";
    private static readonly TimeSpan _startTimeout = TimeSpan.FromMinutes(5);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string> Combinations { get; } = new()
    {
        { "postgres", "s3", "nats" },
        { "postgres", "filesystem", "nats" },
        { "postgres", "s3", "postgres" },
        { "qdrant", "filesystem", "postgres" },
        { "qdrant", "s3", "postgres" },
        { "qdrant", "filesystem", "nats" },
        { "qdrant", "s3", "nats" },
    };

    [Theory]
    [MemberData(nameof(Combinations))]
    public async Task The_journey__stores_parses_and_finds_a_document_on_the_combination(string search, string storage, string queue)
    {
        var everyRun = (search, storage, queue) == ("postgres", "s3", "nats");
        Assert.SkipUnless(everyRun || Environment.GetEnvironmentVariable("PRISMRAG_E2E_MATRIX") == "1", "This combination runs in the nightly provider matrix (PRISMRAG_E2E_MATRIX=1).");
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(
            typeof(AppHostAssembly),
            [
                "--PrismRag:AppHost:Web=false",
                $"--PrismRag:AppHost:Search={search}",
                $"--PrismRag:AppHost:Storage={storage}",
                $"--PrismRag:AppHost:Queue={queue}",
                $"--PrismRag:AppHost:Cache={(everyRun ? "valkey" : "memory")}",
                $"--PrismRag:AppHost:BootstrapCode={code}",
            ],
            Cancellation);
        await using var application = await builder.BuildAsync(Cancellation);
        await application.StartAsync(Cancellation).WaitAsync(_startTimeout, Cancellation);
        foreach (var resource in new[] { "api", "worker" })
        {
            await application.ResourceNotifications.WaitForResourceHealthyAsync(resource, Cancellation).WaitAsync(_startTimeout, Cancellation);
        }

        using var api = application.CreateHttpClient("api");
        var info = await api.GetFromJsonAsync<JsonElement>(new Uri("/api/v1/system/info", UriKind.Relative), Cancellation);
        var plugins = info.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).ToList();
        plugins.Should().Contain(search == "qdrant" ? "search.qdrant" : "search.postgres");
        plugins.Should().Contain(storage == "s3" ? "storage.s3" : "storage.filesystem");
        if (queue == "nats")
        {
            plugins.Should().Contain("queue.nats");
        }

        if (everyRun)
        {
            plugins.Should().Contain("cache.redis");
        }

        using var client = await AdministratorAsync(application, code);
        await SendAsync(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        var dataset = (await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = "Handbook", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" })).GetProperty("id").GetString();
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent("Annual leave is twenty-five days a year, booked through the people team."u8.ToArray()), "files", "leave.txt");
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

    private static async Task<PrismRagClient> AdministratorAsync(DistributedApplication application, string code)
    {
        var address = application.GetEndpoint("api", "http");
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = code, Email = Email, Password = Password, DisplayName = "Administrator" }, cancellationToken: Cancellation);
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
