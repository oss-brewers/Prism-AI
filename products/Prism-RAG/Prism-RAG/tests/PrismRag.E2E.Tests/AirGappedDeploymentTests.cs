using System.Diagnostics;
using System.Text.Json;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The Standard profile air-gapped (WP-9.7, NFR-PORT-007): <c>compose.airgap.yaml</c> over the proxy overlay, every network
/// of the deployment internal but the proxy's, the <c>layout</c> profile installing the layout model pack from an offline
/// bundle with no network at all. The bundle is made once on this (connected) machine, as an operator would make it before
/// carrying it in, under <c>artifacts/model-bundle</c>. The local model endpoint is the scripted one of this machine, reached
/// through a forwarder that joins the backend network as a site's model server would; the tests reach the API through the
/// proxy over TLS.
/// </summary>
public sealed class AirGappedComposeFixture : ComposeFixture
{
    /// <summary>The pack the layout profile installs.</summary>
    public const string Pack = "c-balanced";

    private readonly int _proxyHttpPort = FreePort();

    /// <summary>The port the proxy serves TLS on.</summary>
    public int HttpsPort { get; } = FreePort();

    public override Uri Address => new($"https://localhost:{HttpsPort}/");

    public override Uri EndpointFromContainer => new("http://model-endpoint:8080/v1");

    /// <summary>The folder of the offline bundle: the pack's files at their paths.</summary>
    public static string Bundle { get; } = Path.Combine(SolutionRoot(), "artifacts", "model-bundle", Pack);

    protected override string Profile => "standard";

    // The first start may pull the proxy's and the forwarder's images.
    protected override TimeSpan WaitFor => TimeSpan.FromMinutes(10);

    protected override IEnumerable<(string Image, string Project)> Images =>
    [
        .. base.Images,
        ("prism-rag-parser", "src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj"),
        ("prism-rag-cli", "src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj"),
    ];

    protected override IReadOnlyList<string> ProfileFiles => ["Caddyfile"];

    protected override IReadOnlyList<string> Overlays => ["compose.proxy.yaml", "compose.airgap.yaml"];

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["COMPOSE_PROFILES"] = "layout",
        ["PRISM_RAG_MODEL_BUNDLE"] = Bundle,
        ["PRISM_RAG_MODEL_PACK"] = Pack,
        ["PRISM_RAG_HTTPS_PORT"] = HttpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["PRISM_RAG_PROXY_HTTP_PORT"] = _proxyHttpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["PRISM_RAG_EDGE_SUBNET"] = "172.31.245.0/24",
        ["PRISM_RAG_FRONT_SUBNET"] = "172.31.246.0/24",
        ["SCRIPTED_ENDPOINT"] = $"host.docker.internal:{Endpoint.Port}",
    };

    // The site's model server: a forwarder on the backend network and on a network of its own with a route to this
    // machine, where the scripted endpoint listens. Caddy's image, which the proxy uses already.
    protected override string TestOverride => """
        services:
          model-endpoint:
            image: ${CADDY_IMAGE:-caddy:2.11-alpine}
            command: ["caddy", "reverse-proxy", "--from", ":8080", "--to", "${SCRIPTED_ENDPOINT}"]
            extra_hosts: ["host.docker.internal:host-gateway"]
            networks: [backend, models]
            healthcheck:
              # caddy reverse-proxy runs without its admin endpoint, so the check asks whether the proxy listens (D-R1-40).
              test: ["CMD", "nc", "-z", "127.0.0.1", "8080"]
              interval: 5s
              retries: 12
          api:
            depends_on:
              model-endpoint: { condition: service_healthy }
            environment:
              Prism__Rag__Models__Http__AllowedHosts__0: model-endpoint
          worker:
            environment:
              Prism__Rag__Models__Http__AllowedHosts__0: model-endpoint
        networks:
          models:
        """;

    public override HttpMessageHandler? CreateTransport() => new HttpClientHandler
    {
        // The proxy's certificate comes from its own internal authority.
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        CheckCertificateRevocationList = false,
    };

    public override async ValueTask InitializeAsync()
    {
        await EnsureBundleAsync();
        await base.InitializeAsync();
    }

    // The offline bundle, made on this connected machine with the release's own CLI image when it is not there yet.
    private async Task EnsureBundleAsync()
    {
        var root = Path.GetDirectoryName(Bundle)!;
        var complete = Path.Combine(root, $"{Pack}.complete");
        if (File.Exists(complete))
        {
            return;
        }

        Directory.CreateDirectory(root);
        if (!OperatingSystem.IsWindows())
        {
            // The CLI image runs as a user of its own, which is not the one that made the folder.
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        }

        if ((await DockerAsync(["image", "inspect", $"{ImagePrefix}/prism-rag-cli:{Version}"])).ExitCode != 0)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = SolutionRoot() };
            foreach (var argument in new[] { "publish", "src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj", "-c", "Release", "-t:PublishContainer", "-p:ContainerRuntimeIdentifier=linux-x64", "-p:UseAppHost=false", $"-p:ContainerImageTags={Version}" })
            {
                start.ArgumentList.Add(argument);
            }

            using var publish = Process.Start(start)!;
            var error = publish.StandardError.ReadToEndAsync();
            var output = await publish.StandardOutput.ReadToEndAsync() + await error;
            await publish.WaitForExitAsync();
            publish.ExitCode.Should().Be(0, output);
            (await DockerAsync(["image", "tag", $"prism-rag-cli:{Version}", $"{ImagePrefix}/prism-rag-cli:{Version}"])).ExitCode.Should().Be(0);
        }

        var made = await DockerAsync(["run", "--rm", "-v", $"{root}:/bundle", $"{ImagePrefix}/prism-rag-cli:{Version}", "admin", "models", "install", Pack, "--dir", "/bundle"], within: TimeSpan.FromHours(1));
        made.ExitCode.Should().Be(0, made.Output);
        await File.WriteAllTextAsync(complete, made.Output);
    }
}

/// <summary>The air-gapped deployment's tests, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class AirGappedComposeDeployment : ICollectionFixture<AirGappedComposeFixture>
{
    public const string Name = "Compose standard deployment, air-gapped";
}

/// <summary>
/// <c>AirGappedDeploymentTests</c> (WP-9.7, NFR-PORT-007): with outbound network blocked, the Standard profile starts,
/// installs the layout model pack from an offline bundle, and completes ingest-and-ask against a local model endpoint.
/// </summary>
[Trait("Category", "E2E")]
[Collection(AirGappedComposeDeployment.Name)]
public sealed class AirGappedDeploymentTests(AirGappedComposeFixture fixture)
{
    [Fact]
    public async Task No_container_but_the_proxy__has_a_route_out_of_the_machine()
    {
        var services = await fixture.ComposeAsync("ps", "--format", "json");
        var routed = new List<string>();
        foreach (var line in services.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(line => line.StartsWith('{', StringComparison.Ordinal)))
        {
            using var service = JsonDocument.Parse(line);
            var name = service.RootElement.GetProperty("Service").GetString()!;
            var container = await fixture.InspectAsync(name);
            foreach (var network in container.GetProperty("NetworkSettings").GetProperty("Networks").EnumerateObject())
            {
                var inspected = await ComposeFixture.DockerAsync(["network", "inspect", "--format", "{{.Internal}}", network.Name]);
                if (inspected.Output.Trim() != "true" && name is not ("proxy" or "model-endpoint"))
                {
                    routed.Add($"{name} on {network.Name}");
                }
            }
        }

        var backend = $"{fixture.Project}_backend";
        var probe = await ComposeFixture.DockerAsync(["run", "--rm", "--network", backend, "busybox:1.37", "wget", "-T", "5", "-qO-", "http://example.com/"]);

        services.ExitCode.Should().Be(0, services.Output);
        routed.Should().BeEmpty("every network of the deployment but the proxy's is internal");
        probe.ExitCode.Should().NotBe(0, "a container on the backend network cannot reach the internet");
    }

    [Fact]
    public async Task The_layout_model_pack__is_installed_from_the_offline_bundle_with_no_network()
    {
        var job = await fixture.InspectAsync("model-pack");
        var verified = await fixture.ComposeAsync("run", "--rm", "--no-deps", "-T", "model-pack", "admin", "models", "verify", AirGappedComposeFixture.Pack, "--dir", "/var/lib/prismrag/models");
        var logs = await fixture.ComposeAsync("logs", "--no-color", "model-pack");

        job.GetProperty("State").GetProperty("ExitCode").GetInt32().Should().Be(0, logs.Output);
        job.GetProperty("HostConfig").GetProperty("NetworkMode").GetString().Should().Be("none");
        logs.Output.Should().Contain("copied", "every file came from the bundle");
        verified.ExitCode.Should().Be(0, verified.Output);
        verified.Output.Should().Contain("is complete");
    }

    [Fact]
    public async Task A_document__is_ingested_and_a_question_answered__against_the_local_model_endpoint()
    {
        var client = await Journey.AdministratorAsync(fixture);
        await Journey.ModelsAsync(client, fixture);
        var dataset = await Journey.DatasetAsync(client, "Site manual", "pumps.txt", "The cooling pumps are inspected every Tuesday.");
        var assistant = (await Journey.SendAsync(client, HttpMethod.Post, "api/v1/assistants", new { name = "Site helper", datasets = new[] { dataset } })).GetProperty("id").GetString();

        var answered = await Journey.SendAsync(client, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "When are the cooling pumps inspected?", stream = false });

        answered.GetProperty("answer").GetProperty("content").GetString().Should().Be("The cooling pumps are inspected every Tuesday.");
        answered.GetProperty("answer").GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0);
        fixture.Endpoint.ChatRequests.Should().BeGreaterThan(0, "the answer came from the local model endpoint");
    }
}
