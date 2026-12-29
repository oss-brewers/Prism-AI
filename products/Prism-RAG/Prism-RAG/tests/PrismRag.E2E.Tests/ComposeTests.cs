using System.Diagnostics;
using System.Net;
using System.Text.Json;
using PrismRag.Client;

namespace PrismRag.E2E.Tests;

/// <summary>The tests that share one Compose deployment, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class ComposeDeployment : ICollectionFixture<ComposeFixture>
{
    public const string Name = "Compose deployment";
}

/// <summary>Journey J1 through the public API on a deployment, as a tenant's administrator would go through it.</summary>
internal static class Journey
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>
    /// A client with the tenant's first API key (<see cref="ComposeFixture.TenantKeyAsync"/>), made once for every test
    /// of the deployment. Prism-RAG keeps no accounts (C3.4): a key administers its tenant, and the deployment's models
    /// are Prism Gateway's, given in its settings (<see cref="ComposeFixture.ModelSettings"/>), so there is nothing to sign
    /// in to and no provider to configure.
    /// </summary>
    public static async Task<PrismRagClient> AdministratorAsync(ComposeFixture fixture)
    {
        if (fixture.Administrator is { } made)
        {
            return made;
        }

        var key = await fixture.TenantKeyAsync();
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, MaxRetries = 0, Transport = fixture.CreateTransport(), ApiKey = key });
        fixture.Administrator = client;
        return client;
    }

    /// <summary>
    /// A client of a platform administrator, for the routes a tenant's key cannot call (the search rebuild, the dead
    /// letters): a token of an issuer the deployment trusts, which the deployment files configure none of yet (C7.4), so
    /// the test is skipped without <c>PRISM_RAG_E2E_ADMIN_TOKEN</c>.
    /// </summary>
    public static PrismRagClient PlatformAdministrator(ComposeFixture fixture)
    {
        if (Environment.GetEnvironmentVariable("PRISM_RAG_E2E_ADMIN_TOKEN") is not { Length: > 0 } token)
        {
            Assert.Skip("The compose deployment trusts no token issuer yet; set PRISM_RAG_E2E_ADMIN_TOKEN to a platform administrator's token of one it trusts.");
            return null!;
        }

        return PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, MaxRetries = 0, Transport = fixture.CreateTransport(), ApiKey = token });
    }

    public static async Task<JsonElement> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, HttpStatusCode? expected = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        if (expected is { } status)
        {
            response.StatusCode.Should().Be(status, text);
        }
        else
        {
            response.IsSuccessStatusCode.Should().BeTrue($"{method} {path} answered {(int)response.StatusCode}: {text}");
        }

        return text.Length == 0 ? default : JsonElement.Parse(text).Clone();
    }

    /// <summary>
    /// An ingestion template of the tenant that extends <c>builtin/general@1</c> with the stages given, drafted and
    /// published; its name, which a dataset pins in its <c>templates</c>.
    /// </summary>
    public static async Task<string> TemplateAsync(PrismRagClient client, string name, object stages)
    {
        var document = new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages };
        var draft = await SendAsync(client, HttpMethod.Put, $"rag/v1/templates/ingestion/{name}/draft", new { baseHash = (string?)null, document });
        await SendAsync(client, HttpMethod.Post, $"rag/v1/templates/ingestion/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });
        return name;
    }

    /// <summary>A cited answer to the question from the datasets, given whole (<c>POST /rag/v1/answers</c>, not streamed).</summary>
    public static Task<JsonElement> AnswerAsync(PrismRagClient client, string question, params string[] datasets) =>
        SendAsync(client, HttpMethod.Post, "rag/v1/answers", new { question, datasets, stream = false });

    /// <summary>A dataset with the file uploaded and parsed; its id.</summary>
    public static async Task<string> DatasetAsync(PrismRagClient client, string name, string file, string text)
    {
        var dataset = (await SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "files", file);
            using var uploaded = await client.Http.PostAsync(new Uri($"rag/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        var until = Stopwatch.StartNew();
        while (true)
        {
            var documents = await SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents");
            var status = documents.GetProperty("items")[0].GetProperty("status").GetString();
            if (status == "succeeded")
            {
                return dataset;
            }

            status.Should().NotBe("failed", "the document parses");
            until.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(2), "the document is parsed and indexed in time");
            await Task.Delay(500, Cancellation);
        }
    }
}

/// <summary>
/// The Minimal profile from <c>docker compose up</c> (WP-4.12, implementation document 13 section 9): healthy within
/// 120 s with the migrator done before the application started, journey J1's first answer with a citation, data kept
/// across <c>down</c> and <c>up</c>, and containers that run as a user other than root on a read-only file system.
/// </summary>
[Trait("Category", "E2E")]
[Collection(ComposeDeployment.Name)]
public sealed class ComposeMinimalSmokeTests(ComposeFixture fixture)
{
    [Fact]
    public async Task Up__reaches_healthy_within_120_s__with_the_migrator_done_before_the_application_starts()
    {
        var migrator = await fixture.InspectAsync("migrator");
        var application = await fixture.InspectAsync("prismrag");

        fixture.FirstStart.Should().BeLessThan(ComposeFixture.HealthyWithin);
        migrator.GetProperty("State").GetProperty("ExitCode").GetInt32().Should().Be(0);
        migrator.GetProperty("State").GetProperty("FinishedAt").GetDateTimeOffset()
            .Should().BeBefore(application.GetProperty("State").GetProperty("StartedAt").GetDateTimeOffset());
        application.GetProperty("State").GetProperty("Health").GetProperty("Status").GetString().Should().Be("healthy");
    }

    [Fact]
    public async Task The_containers__run_as_a_user_other_than_root__on_a_read_only_file_system()
    {
        foreach (var service in new[] { "prismrag", "migrator" })
        {
            var container = await fixture.InspectAsync(service);
            container.GetProperty("Config").GetProperty("User").GetString().Should().Be("1654", "the image's user is the chiselled base's 'app'");
            container.GetProperty("HostConfig").GetProperty("ReadonlyRootfs").GetBoolean().Should().BeTrue();
            container.GetProperty("HostConfig").GetProperty("CapDrop").EnumerateArray().Select(capability => capability.GetString()).Should().Contain("ALL");
        }
    }

    [Fact]
    public async Task The_image__keeps_its_culture_data__and_titles_a_problem_in_the_language_asked_for()
    {
        // The chiselled base without ICU runs in globalization-invariant mode, where looking up any culture throws, so
        // every request with an Accept-Language header failed with a 500 (D-R1-32).
        var container = await fixture.InspectAsync("prismrag");
        var environment = container.GetProperty("Config").GetProperty("Env").EnumerateArray().Select(variable => variable.GetString()).ToList();
        environment.Should().NotContain("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true", "localisation needs the culture data of the -extra base");

        var client = await Journey.AdministratorAsync(fixture);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("rag/v1/datasets/ds_00000000000000000000000000000000", UriKind.Relative));
        request.Headers.AcceptLanguage.ParseAdd("de-DE,en;q=0.5");
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, text);
        JsonElement.Parse(text).GetProperty("title").GetString().Should().Be("Die Ressource wurde nicht gefunden.");
    }

    [Fact]
    public async Task Bootstrap__upload__and_a_question_answered_with_a_citation()
    {
        var client = await Journey.AdministratorAsync(fixture);
        var dataset = await Journey.DatasetAsync(client, "Handbook", "leave.txt", "Annual leave is twenty-five days a year.");

        var answer = await Journey.AnswerAsync(client, "How many days of annual leave are there a year?", dataset);

        answer.GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days a year.");
        answer.GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0);
        answer.GetProperty("sources")[0].GetProperty("text").GetString().Should().Contain("twenty-five days");
        fixture.Endpoint.ChatRequests.Should().BeGreaterThan(0, "the answer came through Prism Gateway from the model endpoint the deployment reached");
    }

    [Fact]
    public async Task Down_and_up_again__keeps_the_data()
    {
        var client = await Journey.AdministratorAsync(fixture);
        await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name = "Kept across restarts" });

        (await fixture.ComposeAsync("down")).ExitCode.Should().Be(0);
        var up = await fixture.UpAsync();
        up.ExitCode.Should().Be(0, up.Output);

        // The key is in the database, and is accepted again by the new container; the client is made again.
        fixture.Administrator?.Dispose();
        fixture.Administrator = null;
        var again = await Journey.AdministratorAsync(fixture);
        var datasets = await Journey.SendAsync(again, HttpMethod.Get, "rag/v1/datasets");
        datasets.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Contain("Kept across restarts");
    }
}

/// <summary>NFR-PERF start-up: the application is ready within 30 s of its container starting.</summary>
[Trait("Category", "E2E")]
[Collection(ComposeDeployment.Name)]
public sealed class StartupTimeTests(ComposeFixture fixture)
{
    [Fact]
    public async Task The_application__is_ready_within_30_s_of_a_restart()
    {
        var restarted = Stopwatch.StartNew();
        (await fixture.ComposeAsync("restart", "prismrag")).ExitCode.Should().Be(0);
        fixture.Administrator?.Dispose();
        fixture.Administrator = null;
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, MaxRetries = 0, Transport = fixture.CreateTransport() });
        while (true)
        {
            try
            {
                using var ready = await client.Http.GetAsync(new Uri("health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
                if (ready.IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            restarted.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }

        restarted.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }
}

/// <summary>
/// Journey J1 (product 04) on the context layer, through the public API on the deployment the quick start runs: the
/// tenant's first key, a dataset with a parsed document, retrieval testing, and a streamed answer with a citation. The
/// model is the deployment's Prism Gateway connection; nothing of the answer is stored.
/// </summary>
[Trait("Category", "E2E")]
[Collection(ComposeDeployment.Name)]
public sealed class JourneyJ1Tests(ComposeFixture fixture)
{
    [Fact]
    public async Task J1__from_the_first_key_to_a_cited_streamed_answer()
    {
        var client = await Journey.AdministratorAsync(fixture);
        var whoami = await Journey.SendAsync(client, HttpMethod.Get, "rag/v1/whoami");
        whoami.GetProperty("tenant").GetString().Should().Be(fixture.KeyTenant, "the migrator's first key acts in the tenant it was made for");
        whoami.GetProperty("permissions").GetArrayLength().Should().BeGreaterThan(0, "the first key administers its tenant");

        var dataset = await Journey.DatasetAsync(client, "Policies", "travel.md", "# Travel\n\nTrain tickets are booked through the travel desk.\n");

        var retrieved = await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/retrieval", new { question = "Where are train tickets booked?", datasets = new[] { dataset } });
        retrieved.GetProperty("chunks")[0].GetProperty("text").GetString().Should().Contain("travel desk");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("rag/v1/answers", UriKind.Relative)) { Content = JsonContent.Create(new { question = "Where are train tickets booked?", datasets = new[] { dataset }, stream = true }) };
        using var stream = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var text = await stream.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        stream.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var events = PrismRag.E2E.Tests.Journeys.JourneySupport.Events(text);
        events.Select(item => item.Name).Should().ContainInOrder("retrieval.completed", "content.delta", "citations", "answer.completed");
        var completed = events.Single(item => item.Name == "answer.completed").Data;
        completed.GetProperty("text").GetString().Should().Be("Train tickets are booked through the travel desk.");
        completed.GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0);
    }
}
