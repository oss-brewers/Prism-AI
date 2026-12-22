using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

namespace PrismRag.E2E.Tests;

/// <summary>The tests that share one Compose deployment, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class ComposeDeployment : ICollectionFixture<ComposeFixture>
{
    public const string Name = "Compose deployment";
}

/// <summary>Journey J1 through the public API on a deployment, as an administrator would go through it.</summary>
internal static class Journey
{
    public const string Email = "admin@example.com";

    public const string Password = "a long enough passphrase";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>
    /// The administrator, signed in once for every test of the deployment and created the first time. The first
    /// sign-in also raises the deployment's limit on the authentication routes, which a production host keeps at ten a
    /// minute for each address, as an operator running such tests would.
    /// </summary>
    public static async Task<PrismRagClient> AdministratorAsync(ComposeFixture fixture)
    {
        if (fixture.Administrator is { } signedIn)
        {
            return signedIn;
        }

        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, MaxRetries = 0, Transport = fixture.CreateTransport() }))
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

        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, MaxRetries = 0, Transport = fixture.CreateTransport() });
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = Password }, cancellationToken: Cancellation);
        await SendAsync(client, HttpMethod.Put, "api/v1/admin/settings/ratelimit.authentication_per_minute", new { value = 1000 });
        fixture.Administrator = client;
        return client;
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

        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>
    /// The scripted endpoint as the workspace's model provider, its embedding model added by hand with the width of its
    /// vectors, and its chat and embedding models as the defaults; once for the deployment.
    /// </summary>
    public static async Task ModelsAsync(PrismRagClient client, ComposeFixture fixture)
    {
        var instances = await SendAsync(client, HttpMethod.Get, "api/v1/provider-instances");
        var instance = instances.EnumerateArray().FirstOrDefault(item => item.GetProperty("name").GetString() == "scripted");
        if (instance.ValueKind == JsonValueKind.Undefined)
        {
            instance = await SendAsync(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = "openai-compatible", name = "scripted", baseUrl = fixture.EndpointFromContainer, apiKey = "not-needed" });
        }

        var id = instance.GetProperty("id").GetString();
        var models = await SendAsync(client, HttpMethod.Get, $"api/v1/provider-instances/{id}/models");
        if (!models.ToString().Contains(ScriptedOpenAIEndpoint.EmbeddingModel, StringComparison.Ordinal))
        {
            await SendAsync(client, HttpMethod.Post, $"api/v1/provider-instances/{id}/models", new { name = ScriptedOpenAIEndpoint.EmbeddingModel, capabilities = new[] { "embedding" }, contextWindow = 8192, embeddingDimensions = PrismRag.Testing.Models.HashEmbeddingGenerator.DefaultDimensions });
        }

        await SendAsync(client, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedOpenAIEndpoint.EmbeddingModel}@scripted@openai-compatible" });
        await SendAsync(client, HttpMethod.Put, "api/v1/default-models/chat", new { model = $"{ScriptedOpenAIEndpoint.ChatModel}@scripted@openai-compatible" });
    }

    /// <summary>A dataset with the file uploaded and parsed; its id.</summary>
    public static async Task<string> DatasetAsync(PrismRagClient client, string name, string file, string text)
    {
        var dataset = (await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "files", file);
            using var uploaded = await client.Http.PostAsync(new Uri($"api/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        var until = Stopwatch.StartNew();
        while (true)
        {
            var documents = await SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents");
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
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("api/v1/datasets/ds_00000000000000000000000000000000", UriKind.Relative));
        request.Headers.AcceptLanguage.ParseAdd("de-DE,en;q=0.5");
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, text);
        JsonDocument.Parse(text).RootElement.GetProperty("title").GetString().Should().Be("Die Ressource wurde nicht gefunden.");
    }

    [Fact]
    public async Task Bootstrap__upload__and_a_question_answered_with_a_citation()
    {
        var client = await Journey.AdministratorAsync(fixture);
        await Journey.ModelsAsync(client, fixture);
        var dataset = await Journey.DatasetAsync(client, "Handbook", "leave.txt", "Annual leave is twenty-five days a year.");
        var assistant = (await Journey.SendAsync(client, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", datasets = new[] { dataset } })).GetProperty("id").GetString();

        var answered = await Journey.SendAsync(client, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "How many days of annual leave are there a year?", stream = false });

        var answer = answered.GetProperty("answer");
        answer.GetProperty("content").GetString().Should().Be("Annual leave is twenty-five days a year.");
        answer.GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0);
        answer.GetProperty("references")[0].GetProperty("text").GetString().Should().Contain("twenty-five days");
        fixture.Endpoint.ChatRequests.Should().BeGreaterThan(0, "the answer came from the model provider the deployment reached");
    }

    [Fact]
    public async Task Down_and_up_again__keeps_the_data()
    {
        var client = await Journey.AdministratorAsync(fixture);
        await Journey.ModelsAsync(client, fixture);
        await Journey.SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = "Kept across restarts" });

        (await fixture.ComposeAsync("down")).ExitCode.Should().Be(0);
        var up = await fixture.UpAsync();
        up.ExitCode.Should().Be(0, up.Output);

        // The session ends with the container, whose cookie keys live in memory; the administrator signs in again.
        fixture.Administrator?.Dispose();
        fixture.Administrator = null;
        var again = await Journey.AdministratorAsync(fixture);
        var datasets = await Journey.SendAsync(again, HttpMethod.Get, "api/v1/datasets");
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
/// Journey J1 (product 04) through the public API on the deployment the quick start runs: the first administrator, a
/// model provider, a dataset with a parsed document, retrieval testing, an assistant, and a streamed answer with a
/// citation in a stored conversation.
/// </summary>
[Trait("Category", "E2E")]
[Collection(ComposeDeployment.Name)]
public sealed class JourneyJ1Tests(ComposeFixture fixture)
{
    [Fact]
    public async Task J1__from_the_first_administrator_to_a_cited_answer_in_a_conversation()
    {
        var client = await Journey.AdministratorAsync(fixture);
        var me = await Journey.SendAsync(client, HttpMethod.Get, "api/v1/me");
        me.GetProperty("isPlatformAdmin").GetBoolean().Should().BeTrue("the bootstrap creates the platform's administrator");

        await Journey.ModelsAsync(client, fixture);
        var dataset = await Journey.DatasetAsync(client, "Policies", "travel.md", "# Travel\n\nTrain tickets are booked through the travel desk.\n");

        var retrieved = await Journey.SendAsync(client, HttpMethod.Post, "api/v1/retrieval", new { question = "Where are train tickets booked?", datasets = new[] { dataset } });
        retrieved.GetProperty("chunks")[0].GetProperty("text").GetString().Should().Contain("travel desk");

        var assistant = (await Journey.SendAsync(client, HttpMethod.Post, "api/v1/assistants", new { name = "Travel helper", datasets = new[] { dataset } })).GetProperty("id").GetString();
        var conversation = (await Journey.SendAsync(client, HttpMethod.Post, $"api/v1/assistants/{assistant}/conversations", new { })).GetProperty("id").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/assistants/{assistant}/completions", UriKind.Relative)) { Content = JsonContent.Create(new { question = "Where are train tickets booked?", conversation }) };
        using var stream = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var events = await stream.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        stream.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        events.Should().Contain("event: content.delta").And.Contain("event: citations").And.Contain("event: message.completed");
        var stored = await Journey.SendAsync(client, HttpMethod.Get, $"api/v1/assistants/{assistant}/conversations/{conversation}");
        var answer = stored.GetProperty("messages").EnumerateArray().Last();
        answer.GetProperty("content").GetString().Should().Be("Train tickets are booked through the travel desk.");
        answer.GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0);
    }
}
