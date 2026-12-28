using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Client;

namespace PrismRag.E2E.Tests.Release;

/// <summary>
/// The upgrade harness (WP-9.12): the Minimal profile at the previous release, with two API containers behind a load
/// balancer that sends each request to the first healthy one, as replicas behind an ingress are. The previous release's
/// images are those of <c>PRISM_RAG_UPGRADE_FROM</c>, pulled from <c>PRISM_RAG_IMAGE_PREFIX</c> when this machine does not
/// have them; the release under test is <c>PRISM_RAG_VERSION</c>, whose images <c>./build.ps1 images</c> made. Without
/// <c>PRISM_RAG_UPGRADE_FROM</c> the harness rolls the release under test onto itself, which is what a first release can do.
/// </summary>
public sealed class UpgradeComposeFixture : ComposeFixture
{
    /// <summary>The release under test.</summary>
    public string Next { get; } = Environment.GetEnvironmentVariable("PRISM_RAG_VERSION") ?? "0.1.0";

    /// <summary>The previous release, the one the deployment starts at.</summary>
    public override string Version { get; } = Environment.GetEnvironmentVariable("PRISM_RAG_UPGRADE_FROM") is { Length: > 0 } from
        ? from
        : Environment.GetEnvironmentVariable("PRISM_RAG_VERSION") ?? "0.1.0";

    private static string Prefix => Environment.GetEnvironmentVariable("PRISM_RAG_IMAGE_PREFIX") is { Length: > 0 } prefix ? prefix : ImagePrefix;

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["PRISM_RAG_NEXT_VERSION"] = Next,
        ["PRISM_RAG_IMAGE_PREFIX"] = Prefix,
        ["PRISM_RAG_INGESTION_CONCURRENCY"] = "1",
    };

    // The application's port moves from the API container to the load balancer; the migrator and a second API container of
    // the next release wait under the profile `next`.
    protected override string TestOverride => """
        services:
          prismrag:
            ports: !reset []
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
              Prism__Rag__Models__Http__AllowedHosts__0: host.docker.internal
          migrator-next:
            extends: { file: compose.yaml, service: migrator }
            image: ${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}/prism-rag-migrator:${PRISM_RAG_NEXT_VERSION:?set PRISM_RAG_NEXT_VERSION}
            profiles: [next]
            depends_on: !reset
              postgres: { condition: service_healthy }
          prismrag-next:
            extends: { file: compose.yaml, service: prismrag }
            image: ${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}/prism-rag:${PRISM_RAG_NEXT_VERSION:?set PRISM_RAG_NEXT_VERSION}
            profiles: [next]
            depends_on: !reset
              postgres: { condition: service_healthy }
            ports: !reset []
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
              Prism__Rag__Models__Http__AllowedHosts__0: host.docker.internal
          lb:
            image: ${CADDY_IMAGE:-caddy:2.11-alpine}
            depends_on:
              prismrag: { condition: service_healthy }
            ports: ['${PRISM_RAG_HTTP_PORT}:8080']
            configs: [{ source: caddyfile, target: /etc/caddy/Caddyfile }]
            networks: [backend]
        configs:
          caddyfile:
            content: |
              {
                admin off
              }
              :8080 {
                reverse_proxy prismrag:8080 prismrag-next:8080 {
                  lb_policy first
                  lb_try_duration 30s
                  lb_try_interval 250ms
                  fail_duration 10s
                  health_uri /health/ready
                  health_interval 1s
                  flush_interval -1
                }
              }
        """;

    public override async ValueTask InitializeAsync()
    {
        foreach (var image in new[] { "prism-rag", "prism-rag-migrator" })
        {
            await EnsureAsync($"{Prefix}/{image}:{Version}", pull: true);
            await EnsureAsync($"{Prefix}/{image}:{Next}", pull: false);
        }

        await base.InitializeAsync();
    }

    // An image of the previous release is pulled when missing; one of the release under test is built beforehand.
    private static async Task EnsureAsync(string image, bool pull)
    {
        if ((await DockerAsync(["image", "inspect", image])).ExitCode == 0)
        {
            return;
        }

        var pulled = pull ? await DockerAsync(["pull", image]) : new CommandResult(1, $"{image} is the release under test: build it with ./build.ps1 images (PRISM_RAG_VERSION).");
        pulled.ExitCode.Should().Be(0, pulled.Output);
    }
}

[CollectionDefinition(Name)]
public sealed class UpgradeDeployment : ICollectionFixture<UpgradeComposeFixture>
{
    public const string Name = "Compose deployment being upgraded";
}

/// <summary>
/// The upgrade test (FR-ADM-011, NFR-AVAIL-004, NFR-COMP-003, NFR-COMP-005; WP-9.12, release tier; product E0-7): a
/// deployment of the previous release with data, a suspended run and ingestion in flight is upgraded as the operator guide
/// says: the new release's migrator runs while the old API serves, an API container of the new release starts, and the old
/// one stops gracefully. Requests made all the while through the load balancer all succeed; the suspended run resumes on
/// the new release and ends; every document in flight is indexed; and retrieval answers as before.
/// </summary>
[Trait("Category", "Release")]
[Collection(UpgradeDeployment.Name)]
public sealed class UpgradeTests(UpgradeComposeFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade__with_data__a_suspended_run_and_ingestion_in_flight__loses_no_request_and_no_work()
    {
        var session = await Journey.AdministratorAsync(fixture);
        await Journey.ModelsAsync(session, fixture);
        var key = await Journey.SendAsync(session, HttpMethod.Post, "api/v1/api-keys", new { name = "Upgrade", scopes = new[] { "datasets:read", "datasets:write", "agents:run" } });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, ApiKey = key.GetProperty("secret").GetString(), MaxRetries = 0, Transport = fixture.CreateTransport() });

        // Data, and what retrieval answers on it before the upgrade.
        var dataset = await Journey.DatasetAsync(session, "Handbook", "leave.txt", "Annual leave is twenty-five days a year.");
        var before = await RetrieveAsync(client, dataset);

        // A run suspended for a person's input (the form-filling template asks for the dates).
        var agent = (await Journey.SendAsync(session, HttpMethod.Post, "api/v1/agents", new { name = "Leave", template = "form-filling" })).GetProperty("id").GetString();
        var started = await Journey.SendAsync(session, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "I need some time off.", mode = "test", stream = false });
        started.GetProperty("status").GetString().Should().Be("suspended", started.ToString());
        var run = started.GetProperty("id").GetString();

        // Documents queued behind one another, one worker slot: some are in flight when the hosts roll.
        var inFlight = (await Journey.SendAsync(session, HttpMethod.Post, "api/v1/datasets", new { name = "In flight" })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            for (var index = 0; index < 12; index++)
            {
                body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Repeat($"Clause {index} of the policy applies to every office.", 400)))), "files", $"policy-{index:D2}.txt");
            }

            using var uploaded = await client.Http.PostAsync(new Uri($"api/v1/datasets/{inFlight}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        // Requests all the while, through the load balancer, with the API key, which every API container accepts.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var failures = new List<string>();
        var requests = 0;
        var load = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        using var response = await client.Http.GetAsync(new Uri("api/v1/datasets", UriKind.Relative), stop.Token);
                        Interlocked.Increment(ref requests);
                        if (!response.IsSuccessStatusCode)
                        {
                            var problem = $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(stop.Token)}";
                            lock (failures)
                            {
                                failures.Add(problem);
                            }
                        }
                    }
                    catch (HttpRequestException failure)
                    {
                        lock (failures)
                        {
                            failures.Add(failure.Message);
                        }
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        return;
                    }

                    await Task.Delay(100, CancellationToken.None);
                }
            },
            CancellationToken.None);

        // The upgrade as the operator guide gives it: the migrator of the new release, then the new API, then the old one stopped.
        var migrated = await fixture.ComposeAsync("--profile", "next", "run", "--rm", "--no-deps", "migrator-next");
        migrated.ExitCode.Should().Be(0, migrated.Output);
        var next = await fixture.ComposeAsync("--profile", "next", "up", "-d", "--no-deps", "--wait", "prismrag-next");
        next.ExitCode.Should().Be(0, next.Output);
        (await fixture.ComposeAsync("stop", "-t", "45", "prismrag")).ExitCode.Should().Be(0);
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        await stop.CancelAsync();
        await load;

        failures.Should().BeEmpty($"no request fails while the hosts roll ({requests} made)");
        requests.Should().BeGreaterThan(20);
        (await fixture.InspectAsync("prismrag-next")).GetProperty("Config").GetProperty("Image").GetString().Should().EndWith($":{fixture.Next}");

        // The suspended run resumes on the new release.
        var resumed = await client.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/runs/{run}/responses", UriKind.Relative), new { requestId = await InputRequestAsync(client, agent!, run!), payload = new { from = "1 June", to = "5 June", kind = "annual" } }, Cancellation);
        resumed.StatusCode.Should().Be(HttpStatusCode.OK, await resumed.Content.ReadAsStringAsync(Cancellation));
        var ended = await EndedAsync(client, agent!, run!);
        ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());

        // Every document in flight is indexed, and retrieval answers as it did.
        await IndexedAsync(client, inFlight);
        (await RetrieveAsync(client, dataset)).Should().Equal(before);
    }


    private static async Task<IReadOnlyList<string>> RetrieveAsync(PrismRagClient client, string dataset)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("api/v1/retrieval", UriKind.Relative), new { question = "How many days of annual leave are there a year?", datasets = new[] { dataset } }, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        return [.. body.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!)];
    }

    // The id of the input the suspended run waits for, from its events.
    private static async Task<string> InputRequestAsync(PrismRagClient client, string agent, string run)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agent}/runs/{run}/events", UriKind.Relative));
        using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        string? type = null;
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                type = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && type == "input.requested")
            {
                using var data = JsonDocument.Parse(line[6..]);
                return data.RootElement.GetProperty("data").GetProperty("requestId").GetString()!;
            }
        }

        throw new InvalidOperationException("The run's events ended without the input it waits for.");
    }

    private static async Task<JsonElement> EndedAsync(PrismRagClient client, string agent, string run)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var state = await client.Http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/agents/{agent}/runs/{run}", UriKind.Relative), Cancellation);
            if (state.GetProperty("status").GetString() is "succeeded" or "failed" or "cancelled")
            {
                return state;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(2), $"the run ends; it was last {state}");
            await Task.Delay(500, Cancellation);
        }
    }

    private static async Task IndexedAsync(PrismRagClient client, string dataset)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var documents = (await client.Http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/datasets/{dataset}/documents?limit=100", UriKind.Relative), Cancellation)).GetProperty("items").EnumerateArray().ToList();
            if (documents.Any(document => document.GetProperty("status").GetString() == "failed"))
            {
                var runs = await client.Http.GetStringAsync(new Uri($"api/v1/datasets/{dataset}/ingestion-runs", UriKind.Relative), Cancellation);
                documents.Where(document => document.GetProperty("status").GetString() == "failed").Should().BeEmpty($"no document in flight fails because the hosts rolled; the runs: {runs}");
            }

            if (documents.Count == 12 && documents.All(document => document.GetProperty("status").GetString() == "succeeded"))
            {
                return;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5), "every document in flight is indexed after the upgrade");
            await Task.Delay(1000, Cancellation);
        }
    }
}
