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
    protected override string TestOverride => $$"""
        services:
          prismrag:
            ports: !reset []
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
        {{ModelSettings}}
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
        {{ModelSettings}}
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
/// deployment of the previous release with data, a published template pinned by a dataset, and ingestion in flight is
/// upgraded as the operator guide says: the new release's migrator runs while the old API serves, an API container of the
/// new release starts, and the old one stops gracefully. Requests made all the while through the load balancer all
/// succeed; every document in flight is indexed; retrieval answers as before, and an answer cites the same passage; the
/// pinned template stays pinned and ingests a document uploaded after the upgrade.
/// </summary>
[Trait("Category", "Release")]
[Collection(UpgradeDeployment.Name)]
public sealed class UpgradeTests(UpgradeComposeFixture fixture)
{
    private const string Question = "How many days of annual leave are there a year?";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade__with_data__a_pinned_template_and_ingestion_in_flight__loses_no_request_and_no_work()
    {
        var session = await Journey.AdministratorAsync(fixture);
        var key = await Journey.SendAsync(session, HttpMethod.Post, "rag/v1/api-keys", new { name = "Upgrade", scopes = new[] { "datasets:read", "datasets:write" } });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Address, ApiKey = key.GetProperty("secret").GetString(), MaxRetries = 0, Transport = fixture.CreateTransport() });

        // Data, and what retrieval and an answer give on it before the upgrade.
        var dataset = await Journey.DatasetAsync(session, "Handbook", "leave.txt", "Annual leave is twenty-five days a year.");
        var before = await RetrieveAsync(client, dataset);
        var answered = (await Journey.AnswerAsync(client, Question, dataset)).GetProperty("text").GetString();

        // Documents queued behind one another, one worker slot, in a dataset that pins a template of the tenant: some are
        // in flight when the hosts roll.
        var template = await Journey.TemplateAsync(session, "upgrade-policies", new { chunk = new { chunker = "token", chunkSize = 128, overlapPercent = 0 } });
        var inFlight = (await Journey.SendAsync(session, HttpMethod.Post, "rag/v1/datasets", new { name = "In flight", templates = new[] { template } })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            for (var index = 0; index < 12; index++)
            {
                body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Repeat($"Clause {index} of the policy applies to every office.", 400)))), "files", $"policy-{index:D2}.txt");
            }

            using var uploaded = await client.Http.PostAsync(new Uri($"rag/v1/datasets/{inFlight}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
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
                        using var response = await client.Http.GetAsync(new Uri("rag/v1/datasets", UriKind.Relative), stop.Token);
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

        // Every document in flight is indexed, retrieval answers as it did, and the answer is the same.
        await IndexedAsync(client, inFlight, 12);
        (await RetrieveAsync(client, dataset)).Should().Equal(before);
        (await Journey.AnswerAsync(client, Question, dataset)).GetProperty("text").GetString().Should().Be(answered, "the new release answers from the same passage");

        // The template stays pinned, and ingests a document uploaded after the upgrade.
        var pinned = await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{inFlight}");
        pinned.GetProperty("templates").EnumerateArray().Select(item => item.GetString()).Should().Contain(name => name!.Contains(template, StringComparison.Ordinal));
        using (var body = new MultipartFormDataContent())
        {
            body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("Clause 12 of the policy was added after the upgrade.")), "files", "policy-12.txt");
            using var uploaded = await client.Http.PostAsync(new Uri($"rag/v1/datasets/{inFlight}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        await IndexedAsync(client, inFlight, 13);
    }

    private static async Task<IReadOnlyList<string>> RetrieveAsync(PrismRagClient client, string dataset)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("rag/v1/retrieval", UriKind.Relative), new { question = Question, datasets = new[] { dataset } }, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        return [.. body.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!)];
    }

    private static async Task IndexedAsync(PrismRagClient client, string dataset, int count)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var documents = (await client.Http.GetFromJsonAsync<JsonElement>(new Uri($"rag/v1/datasets/{dataset}/documents?limit=100", UriKind.Relative), Cancellation)).GetProperty("items").EnumerateArray().ToList();
            if (documents.Any(document => document.GetProperty("status").GetString() == "failed"))
            {
                var runs = await client.Http.GetStringAsync(new Uri($"rag/v1/datasets/{dataset}/ingestion-runs", UriKind.Relative), Cancellation);
                documents.Where(document => document.GetProperty("status").GetString() == "failed").Should().BeEmpty($"no document in flight fails because the hosts rolled; the runs: {runs}");
            }

            if (documents.Count == count && documents.All(document => document.GetProperty("status").GetString() == "succeeded"))
            {
                return;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5), "every document in flight is indexed after the upgrade");
            await Task.Delay(1000, Cancellation);
        }
    }
}
