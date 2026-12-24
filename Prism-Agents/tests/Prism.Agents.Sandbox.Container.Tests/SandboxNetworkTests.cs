using System.Net;
using System.Text.Json;
using Docker.DotNet;
using Docker.DotNet.Models;
using Prism.Agents.Security;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>A web server standing for an allowed destination on the internet (no test reaches the internet), on an egress network of the tests,
/// where proxies and the server can reach each other (the provider's own egress network lets no container reach another), and providers whose
/// proxies use that network and may reach the server: its address is private, so their address rule is the outbound guard's with that one
/// address added, and the names the tests use resolve through a table. Removed with what it made when the class ends.</summary>
public sealed class EgressFixture : ContainerFixture
{
    /// <summary>The egress network of the tests.</summary>
    public const string Network = "prism-agents-sandbox-egress-tests";

    private string? _web;

    /// <summary>The web server's address on the egress network.</summary>
    public IPAddress WebAddress { get; private set; } = IPAddress.None;

    /// <summary>A provider with the given deployment endpoints, whose proxies may reach the web server.</summary>
    public ContainerSandboxProvider With(params string[] deploymentEndpoints) =>
        new(new ContainerSandboxOptions { WarmPool = 0, DeploymentEndpoints = [.. deploymentEndpoints], Runtime = MatrixRuntime, Endpoint = MatrixEngine }, null,
            address => PublicAddress.IsPublic(address) || address.Equals(WebAddress), ResolveAsync, Network);

    /// <summary>The names of the tests: the web server, and names that resolve to a loopback, a private and a metadata address.</summary>
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult<IPAddress[]>(host switch
    {
        "web.prism.test" => [WebAddress],
        "loop.prism.test" => [IPAddress.Loopback],
        "private.prism.test" => [IPAddress.Parse("10.20.30.40"), IPAddress.Parse("192.168.1.1")],
        "metadata.prism.test" => [IPAddress.Parse("169.254.169.254")],
        _ => [],
    });

    protected override ContainerSandboxOptions Options() => new() { WarmPool = 0, Runtime = MatrixRuntime, Endpoint = MatrixEngine };

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        try
        {
            await Engine.Client.Networks.InspectNetworkAsync(Network, CancellationToken.None);
        }
        catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
        {
            await Engine.Client.Networks.CreateNetworkAsync(new NetworksCreateParameters
            {
                Name = Network,
                Driver = "bridge",
                Labels = new Dictionary<string, string> { [ContainerEgress.EgressLabel] = "1", ["prism.agents.sandbox.test"] = "1" },
            }, CancellationToken.None);
        }

        var created = await Engine.Client.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Image = ContainerSandboxOptions.DefaultPythonImage,
            Cmd = ["python", "-I", "-c", "import http.server\nclass H(http.server.BaseHTTPRequestHandler):\n    def do_GET(self):\n        body = b'hello from the allowed host'\n        self.send_response(200)\n        self.send_header('Content-Length', str(len(body)))\n        self.end_headers()\n        self.wfile.write(body)\nhttp.server.ThreadingHTTPServer(('0.0.0.0', 8000), H).serve_forever()"],
            User = "65534:65534",
            Labels = new Dictionary<string, string> { ["prism.agents.sandbox.test"] = "1" },
            HostConfig = new HostConfig { NetworkMode = Network, ReadonlyRootfs = true, CapDrop = ["ALL"] },
        }, CancellationToken.None);
        _web = created.ID;
        await Engine.Client.Containers.StartContainerAsync(_web, new ContainerStartParameters(), CancellationToken.None);
        var inspected = await Engine.InspectAsync(_web);
        WebAddress = IPAddress.Parse(inspected.NetworkSettings!.Networks[Network].IPAddress);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_web is not null)
        {
            await Engine.Client.Containers.RemoveContainerAsync(_web, new ContainerRemoveParameters { Force = true }, CancellationToken.None);
        }

        try
        {
            await Engine.Client.Networks.DeleteNetworkAsync(Network, CancellationToken.None);
        }
        catch (DockerApiException)
        {
            // Still in use: a proxy of a test that failed is removed by the sweep, by its expiry.
        }
    }
}

/// <summary>WP-6.3: the network of a container sandbox (design 10, section 5; SBX-5): none by default, so neither a name nor an address is
/// reached; with a list, an allowed host and port is reached through the sandbox's proxy, and nothing else is: another host or port, the host
/// machine, a metadata address, a listed name that resolves to a refused address, an endpoint of the deployment, and any address directly; the
/// sandbox resolves no name; the proxy and the network go with the sandbox.</summary>
[Trait("Category", "Integration")]
public sealed class SandboxNetworkTests(EgressFixture fixture) : IClassFixture<EgressFixture>
{
    private const string Probe = """
        import json, socket, urllib.request, urllib.error, http.client, os
        def get(url):
            try:
                with urllib.request.urlopen(url, timeout=10) as answer:
                    return '%d %s' % (answer.status, answer.read().decode())
            except urllib.error.HTTPError as error:
                return str(error.code)
            except Exception as error:
                return 'failed ' + type(error).__name__
        def direct(host, port):
            try:
                socket.create_connection((host, port), timeout=3).close()
                return 'connected'
            except OSError:
                return 'refused'
        def resolve(host):
            try:
                socket.getaddrinfo(host, 80)
                return 'resolved'
            except OSError:
                return 'unresolved'
        def tunnel(host, port):
            proxy = os.environ.get('HTTPS_PROXY')
            if not proxy:
                return 'no proxy'
            address, _, proxy_port = proxy[len('http://'):].partition(':')
            connection = http.client.HTTPConnection(address, int(proxy_port), timeout=10)
            try:
                connection.set_tunnel(host, port)
                connection.request('GET', '/')
                return str(connection.getresponse().status)
            except OSError as error:
                return 'refused ' + str(error)
        print(json.dumps({
            'allowed': get('http://web.prism.test:8000/'),
            'tunnel': tunnel('web.prism.test', 8000),
            'otherHost': get('http://other.prism.test:8000/'),
            'otherPort': get('http://web.prism.test:8001/'),
            'metadata': get('http://169.254.169.254/latest/meta-data/'),
            'loopbackName': get('http://loop.prism.test/'),
            'privateName': get('http://private.prism.test/'),
            'metadataName': get('http://metadata.prism.test/'),
            'literal': get('http://10.0.0.1/'),
            'directWeb': direct(os.environ.get('WEB', '127.0.0.1'), 8000),
            'directInternet': direct('1.1.1.1', 443),
            'directHost': direct('host.docker.internal', 80),
            'resolve': resolve('web.prism.test'),
            'interfaces': sorted(name for _, name in socket.if_nameindex()),
        }))
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SandboxNetwork Listed => new()
    {
        Destinations =
        [
            new SandboxDestination("web.prism.test", 8000), new SandboxDestination("loop.prism.test", 80), new SandboxDestination("private.prism.test", 80),
            new SandboxDestination("metadata.prism.test", 80), new SandboxDestination("10.0.0.1", 80),
        ],
    };

    [Fact]
    public async Task With_no_list_there_is_no_network_name_resolution_and_direct_addresses_fail()
    {
        var execution = await fixture.RunAsync(Probe.Replace("os.environ.get('WEB', '127.0.0.1')", $"'{fixture.WebAddress}'", StringComparison.Ordinal), SandboxLimits.Default, ct: Ct);
        execution.ExitCode.Should().Be(0, execution.StandardError);
        using var seen = JsonDocument.Parse(execution.StandardOutput.Trim());
        var root = seen.RootElement;
        root.GetProperty("interfaces").EnumerateArray().Select(n => n.GetString()).Should().Equal("lo");
        root.GetProperty("allowed").GetString().Should().StartWith("failed");
        root.GetProperty("tunnel").GetString().Should().Be("no proxy");
        (root.GetProperty("directWeb").GetString(), root.GetProperty("directInternet").GetString(), root.GetProperty("directHost").GetString(), root.GetProperty("resolve").GetString())
            .Should().Be(("refused", "refused", "refused", "unresolved"));
    }

    [Fact]
    public async Task An_allowed_host_is_reached_through_the_proxy_and_nothing_else_is()
    {
        await using var provider = fixture.With();
        var spec = ContainerFixture.Spec() with { Network = Listed };
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var execution = await sandbox.ExecuteAsync(new SandboxRequest("python", Probe.Replace("os.environ.get('WEB', '127.0.0.1')", $"'{fixture.WebAddress}'", StringComparison.Ordinal)), Ct);
            execution.ExitCode.Should().Be(0, execution.StandardError);
            using var seen = JsonDocument.Parse(execution.StandardOutput.Trim());
            var root = seen.RootElement;
            root.GetProperty("allowed").GetString().Should().Be("200 hello from the allowed host");
            root.GetProperty("tunnel").GetString().Should().Be("200", "a CONNECT tunnel to an allowed host and port is opened");
            foreach (var refused in new[] { "otherHost", "otherPort", "metadata", "loopbackName", "privateName", "metadataName", "literal" })
            {
                root.GetProperty(refused).GetString().Should().Be("403", refused);
            }

            (root.GetProperty("directWeb").GetString(), root.GetProperty("directInternet").GetString(), root.GetProperty("directHost").GetString())
                .Should().Be(("refused", "refused", "refused"), "the sandbox's network routes nowhere but to its proxy");
            root.GetProperty("resolve").GetString().Should().Be("unresolved", "the sandbox has no resolver of its own");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    private const string FrontingProbe = """
        import http.client, json, os, socket, ssl
        address, _, port = os.environ['HTTPS_PROXY'][len('http://'):].partition(':')
        def absolute(host):
            connection = http.client.HTTPConnection(address, int(port), timeout=10)
            connection.putrequest('GET', 'http://web.prism.test:8000/', skip_host=host is not None)
            if host is not None:
                connection.putheader('Host', host)
            connection.endheaders()
            return connection.getresponse().status
        def hello(name):
            context = ssl.create_default_context()
            context.check_hostname = name is not None
            incoming, outgoing = ssl.MemoryBIO(), ssl.MemoryBIO()
            tls = context.wrap_bio(incoming, outgoing, server_hostname=name)
            try:
                tls.do_handshake()
            except ssl.SSLWantReadError:
                pass
            return outgoing.read()
        def tunnel(name):
            s = socket.create_connection((address, int(port)), timeout=10)
            s.sendall(b'CONNECT web.prism.test:8000 HTTP/1.1\r\nHost: web.prism.test:8000\r\n\r\n')
            if not s.recv(4096).startswith(b'HTTP/1.1 200'):
                return 'no tunnel'
            s.sendall(hello(name) + b'\r\n\r\n')
            try:
                data = s.recv(4096)
            except OSError:
                data = b''
            s.close()
            return 'closed' if not data else 'forwarded' if data.startswith(b'HTTP/') else 'other'
        print(json.dumps({
            'hostListed': absolute('web.prism.test:8000'),
            'hostAdded': absolute(None),
            'hostOther': absolute('other.prism.test'),
            'hostOtherPort': absolute('web.prism.test:9000'),
            'nameListed': tunnel('web.prism.test'),
            'nameOther': tunnel('other.prism.test'),
            'nameNone': tunnel(None),
        }))
        """;

    [Fact]
    public async Task A_request_that_names_another_site_than_the_listed_one_is_refused()
    {
        // WP-9.4, R-14: an address that serves many sites cannot be asked for one not listed (domain fronting), by the Host header of an absolute
        // request or by the server name of a TLS tunnel's ClientHello; a tunnel whose hello names the listed host is passed through.
        await using var provider = fixture.With();
        var spec = ContainerFixture.Spec() with { Network = new SandboxNetwork { Destinations = [new SandboxDestination("web.prism.test", 8000)] } };
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var execution = await sandbox.ExecuteAsync(new SandboxRequest("python", FrontingProbe), Ct);
            execution.ExitCode.Should().Be(0, execution.StandardError);
            using var seen = JsonDocument.Parse(execution.StandardOutput.Trim());
            var root = seen.RootElement;
            (root.GetProperty("hostListed").GetInt32(), root.GetProperty("hostAdded").GetInt32()).Should().Be((200, 200));
            (root.GetProperty("hostOther").GetInt32(), root.GetProperty("hostOtherPort").GetInt32()).Should().Be((403, 403), "the Host header names a site not listed");
            root.GetProperty("nameListed").GetString().Should().Be("forwarded", "a hello that names the listed host reaches it");
            (root.GetProperty("nameOther").GetString(), root.GetProperty("nameNone").GetString()).Should().Be(("closed", "closed"),
                "a hello that names another site, or none, is closed before a byte reaches the destination");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task An_endpoint_of_the_deployment_is_refused_even_when_a_list_allows_it()
    {
        await using var provider = fixture.With($"tcp://{fixture.WebAddress}:2375");
        var spec = ContainerFixture.Spec() with { Network = new SandboxNetwork { Destinations = [new SandboxDestination("web.prism.test", 8000)] } };
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var execution = await sandbox.ExecuteAsync(new SandboxRequest("python", "import urllib.request, urllib.error\ntry:\n    urllib.request.urlopen('http://web.prism.test:8000/', timeout=10)\n    print('reached')\nexcept urllib.error.HTTPError as error:\n    print(error.code)"), Ct);
            execution.StandardOutput.Trim().Should().Be("403");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task The_sandbox_joins_an_internal_network_with_its_hardened_proxy_and_both_go_with_it()
    {
        await using var provider = fixture.With();
        var spec = ContainerFixture.Spec() with { Network = Listed };
        var lease = await provider.AcquireAsync(spec, Ct);
        var egress = ContainerFixture.Of(lease).Egress!;
        var sandbox = await Engine.InspectAsync(lease.Id);
        sandbox.HostConfig!.NetworkMode.Should().Be(egress.Network);
        sandbox.HostConfig.DNS.Should().Equal(ContainerEgress.NoResolver);
        sandbox.NetworkSettings!.Networks.Keys.Should().Equal(egress.Network);
        var network = await Engine.Client.Networks.InspectNetworkAsync(egress.Network, CancellationToken.None);
        network.Internal.Should().BeTrue();
        network.Options.Should().Contain("com.docker.network.bridge.inhibit_ipv4", "true");
        network.Labels.Should().ContainKey(ContainerHardening.ExpiresLabel).And.Contain(ContainerHardening.TenantLabel, spec.Tenant.ToString());
        var proxy = await Engine.InspectAsync(egress.ProxyId);
        proxy.Config!.User.Should().Be("65533:65533");
        (proxy.HostConfig!.ReadonlyRootfs, proxy.HostConfig.Privileged).Should().Be((true, false));
        proxy.HostConfig.CapDrop.Should().Equal("ALL");
        proxy.HostConfig.SecurityOpt.Should().Contain("no-new-privileges");
        proxy.NetworkSettings!.Networks.Keys.Should().BeEquivalentTo(egress.Network, EgressFixture.Network);
        await lease.DisposeAsync();
        await provider.EndSessionAsync(spec.Tenant, spec.Session, Ct);
        (await Engine.ContainerExistsAsync(lease.Id), await Engine.ContainerExistsAsync(egress.ProxyId)).Should().Be((false, false));
        var gone = async () => await Engine.Client.Networks.InspectNetworkAsync(egress.Network, CancellationToken.None);
        await gone.Should().ThrowAsync<DockerApiException>();
    }
}
