using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The Standard profile of <c>deploy/compose/standard</c> with every optional profile of WP-8.11 on and the TLS proxy
/// overlay laid over it (implementation document 13, sections 4 and 9): <c>s3</c> with the blobs in its object store,
/// <c>valkey</c> as the cache and the leases, <c>nats</c> as the queue's transport and the event bus, <c>sandbox</c> with
/// the executor selected, <c>observability</c> with the hosts sending to the collector, and <c>ollama</c>. The API's port is
/// published again beside the proxy's, for the tests' own requests.
/// </summary>
public sealed class FullStandardComposeFixture : ComposeFixture
{
    /// <summary>The port the proxy serves TLS on.</summary>
    public int HttpsPort { get; } = FreePort();

    /// <summary>The port the dashboard is published on, on this machine only.</summary>
    public int DashboardPort { get; } = FreePort();

    private readonly int _proxyHttpPort = FreePort();

    protected override string Profile => "standard";

    // The first start pulls the images of six services.
    protected override TimeSpan WaitFor => TimeSpan.FromMinutes(20);

    protected override IEnumerable<(string Image, string Project)> Images =>
    [
        .. base.Images,
        ("worker", "src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj"),
        ("sandbox-executor", "sandbox-executor"),
    ];

    protected override IReadOnlyList<string> ProfileFiles => ["objectstore.env.example", "otel-collector.yaml", "Caddyfile"];

    protected override IReadOnlyList<string> Overlays => ["compose.proxy.yaml"];

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["COMPOSE_PROFILES"] = "s3,valkey,nats,sandbox,observability,ollama",
        ["PRISMRAG_BLOB_PROVIDER"] = "s3",
        ["PRISMRAG_QUEUE_PROVIDER"] = "nats",
        ["PRISMRAG_CACHE_PROVIDER"] = "redis",
        ["PRISMRAG_LEASE_PROVIDER"] = "redis",
        ["PRISMRAG_SANDBOX_PROVIDER"] = "remote",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://otel-collector:4317",
        ["PRISMRAG_HTTPS_PORT"] = HttpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["PRISMRAG_PROXY_HTTP_PORT"] = _proxyHttpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["DASHBOARD_PORT"] = DashboardPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["PRISMRAG_EDGE_SUBNET"] = "172.31.247.0/24",
    };

    protected override string TestOverride => """
        services:
          api:
            ports: ["${PRISMRAG_HTTP_PORT}:8080"]
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
              PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
          worker:
            extra_hosts: ["host.docker.internal:host-gateway"]
            environment:
              PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
        """;
}

/// <summary>The tests that share the deployment with every profile on, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class FullStandardComposeDeployment : ICollectionFixture<FullStandardComposeFixture>
{
    public const string Name = "Compose standard deployment with every profile";
}

/// <summary>
/// <c>ComposeStandardFullSmokeTests</c> (WP-8.11): with every optional profile on, the deployment reaches healthy on the
/// providers they select and passes a short ingest-and-ask scenario; the sandbox executor runs a program for the API and
/// has no route to the backend or the internet; the proxy serves the API over TLS; the dashboard and the local model
/// server answer.
/// </summary>
[Trait("Category", "E2E")]
[Collection(FullStandardComposeDeployment.Name)]
public sealed class ComposeStandardFullSmokeTests(FullStandardComposeFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_profile__reaches_healthy__and_the_hosts_run_on_the_providers_it_selects()
    {
        var services = await fixture.ComposeAsync("ps", "--format", "json");
        var client = await Journey.AdministratorAsync(fixture);
        var info = await Journey.SendAsync(client, HttpMethod.Get, "api/v1/system/info");

        services.ExitCode.Should().Be(0, services.Output);
        foreach (var service in new[] { "api", "worker", "objectstore", "valkey", "nats", "sandbox-executor", "otel-collector", "dashboard", "ollama", "proxy" })
        {
            services.Output.Should().Contain($"\"Service\":\"{service}\"", $"the {service} service runs");
        }

        services.Output.Should().NotContain("\"Health\":\"unhealthy\"");
        info.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain(["storage.s3", "queue.nats", "cache.redis", "sandbox.remote"]);
    }

    [Fact]
    public async Task A_document__is_stored_in_the_object_store__parsed_by_the_worker_through_NATS__and_found()
    {
        var client = await Journey.AdministratorAsync(fixture);
        await Journey.ModelsAsync(client, fixture);

        var dataset = await Journey.DatasetAsync(client, "Fleet", "vans.txt", "Every delivery van is serviced at the Harwell depot each spring.");
        var retrieved = await Journey.SendAsync(client, HttpMethod.Post, "api/v1/retrieval", new { question = "Where are the delivery vans serviced?", datasets = new[] { dataset } });
        var objects = await fixture.ComposeAsync("exec", "-T", "objectstore", "sh", "-c", "find /data -type f | head -50");

        retrieved.GetProperty("chunks")[0].GetProperty("text").GetString().Should().Contain("Harwell depot");
        objects.Output.Should().Contain("prismrag", "the blobs are in the object store's bucket");
    }

    [Fact]
    public async Task The_sandbox_executor__runs_a_program_for_the_API__and_has_no_route_to_the_backend_or_the_internet()
    {
        var client = await Journey.AdministratorAsync(fixture);

        var tested = await Journey.SendAsync(client, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "remote", language = "python" });
        var backend = await fixture.ComposeAsync("exec", "-T", "sandbox-executor", "python3", "-c", "import socket; socket.create_connection(('postgres', 5432), 3)");
        var internet = await fixture.ComposeAsync("exec", "-T", "sandbox-executor", "python3", "-c", "import socket; socket.create_connection(('1.1.1.1', 53), 3)");

        tested.GetProperty("succeeded").GetBoolean().Should().BeTrue(tested.ToString());
        backend.ExitCode.Should().NotBe(0, "the executor's network has no route to PostgreSQL");
        internet.ExitCode.Should().NotBe(0, "the executor's network has no route out");
    }

    [Fact]
    public async Task The_proxy__serves_the_API_over_TLS__and_the_dashboard_and_the_model_server_answer()
    {
        await using var services = new ServiceCollection()
            .AddHttpClient("tls")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator, CheckCertificateRevocationList = false })
            .Services
            .AddHttpClient()
            .BuildServiceProvider();
        var factory = services.GetRequiredService<IHttpClientFactory>();
        using var tls = factory.CreateClient("tls");
        using var plain = factory.CreateClient();

        using var ready = await tls.GetAsync(new Uri($"https://localhost:{fixture.HttpsPort}/health/ready"), Cancellation);
        var info = await tls.GetFromJsonAsync<JsonElement>(new Uri($"https://localhost:{fixture.HttpsPort}/api/v1/system/info"), Cancellation);
        using var dashboard = await plain.GetAsync(new Uri($"http://127.0.0.1:{fixture.DashboardPort}/"), Cancellation);
        var models = await fixture.ComposeAsync("exec", "-T", "ollama", "ollama", "list");

        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        info.GetProperty("version").GetString().Should().NotBeNullOrEmpty();
        ((int)dashboard.StatusCode).Should().BeLessThan(500, "the dashboard answers on this machine");
        models.ExitCode.Should().Be(0, models.Output);
    }
}
