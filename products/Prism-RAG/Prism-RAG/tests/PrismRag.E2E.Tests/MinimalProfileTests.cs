using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The Minimal profile of <c>deploy/compose/minimal</c> from the built images (C7.3; L11, section 7; release criterion 6):
/// PostgreSQL, the migrator and one application container, and nothing else but a scripted model endpoint on this
/// machine, which the deployment reaches as a Prism Gateway connection given in its settings (the operator's
/// <c>models.env</c>; <see cref="ComposeFixture.ModelSettings"/>). The first API key of a tenant is made by the migrator
/// (<c>--bootstrap</c>), as an operator makes it.
/// </summary>
public sealed class MinimalProfileFixture : ComposeFixture
{
    /// <summary>The tenant the tests' key administers.</summary>
    public const string Tenant = "minimal-e2e";

    /// <summary>The tenant's first API key, which the migrator printed.</summary>
    public string ApiKey { get; private set; } = string.Empty;

    public override string KeyTenant => Tenant;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();

        // The migrator migrates again (nothing to do) and makes the tenant's first key, which it prints once.
        ApiKey = await TenantKeyAsync();
    }

    /// <summary>A client of the deployment that presents the tenant's key.</summary>
    public HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        return client;
    }
}

/// <summary>The tests that share one Minimal deployment.</summary>
[CollectionDefinition(Name)]
public sealed class MinimalProfileDeployment : ICollectionFixture<MinimalProfileFixture>
{
    public const string Name = "Compose Minimal profile";
}

/// <summary>
/// <c>MinimalProfileTests</c> (C7.3): the Minimal profile starts from the built assets with PostgreSQL and a scripted model
/// endpoint and nothing else, ingests a fixture and answers a question from it, with a citation.
/// </summary>
[Trait("Category", "E2E")]
[Collection(MinimalProfileDeployment.Name)]
public sealed class MinimalProfileTests(MinimalProfileFixture fixture)
{
    private const string Fixture = "Form RX-4471 must be filed with the records office by the end of March. Late filings are charged a fee of forty pounds.";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_profile__runs_PostgreSQL__the_migration_and_one_application_container__and_nothing_else()
    {
        var services = await fixture.ComposeAsync("ps", "-a", "--format", "{{.Service}} {{.State}}");
        var application = await fixture.InspectAsync("prismrag");

        services.ExitCode.Should().Be(0, services.Output);
        services.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.Split(' ')[0])
            .Should().BeEquivalentTo(["postgres", "volumes-init", "migrator", "prismrag"], "the Minimal profile has no other service");
        application.GetProperty("Config").GetProperty("Image").GetString().Should().StartWith($"{ComposeFixture.ImagePrefix}/prism-rag:");
        application.GetProperty("Config").GetProperty("Env").EnumerateArray().Select(variable => variable.GetString()).Should().Contain("Prism__Rag__Host__Roles=all");
        fixture.FirstStart.Should().BeLessThan(ComposeFixture.HealthyWithin, "the profile is healthy within its limit");
    }

    [Fact]
    public async Task A_fixture__is_ingested__and_a_question_about_it_is_answered_with_a_citation()
    {
        using var client = fixture.CreateClient();

        var dataset = (await SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name = "Records office" })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(Fixture)), "files", "filing.txt");
            using var uploaded = await client.PostAsync(new Uri($"rag/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        // The application container parses and indexes the document itself: the profile has no worker.
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var documents = await SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents");
            var status = documents.GetProperty("items")[0].GetProperty("status").GetString();
            if (status == "succeeded")
            {
                break;
            }

            status.Should().NotBe("failed", "the fixture is ingested");
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(3), "the fixture is ingested in time");
            await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
        }

        var answer = await SendAsync(client, HttpMethod.Post, "rag/v1/answers", new { question = "When must form RX-4471 be filed?", datasets = new[] { dataset }, stream = false });

        answer.GetProperty("text").GetString().Should().Contain("March", "the answer comes from the fixture");
        answer.GetProperty("sources").GetArrayLength().Should().BeGreaterThan(0, "the answer names the passage it used");
        fixture.Endpoint.ChatRequests.Should().BeGreaterThan(0, "the answer was generated through Prism Gateway by the scripted endpoint");
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {path} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonElement.Parse(text).Clone();
    }
}
