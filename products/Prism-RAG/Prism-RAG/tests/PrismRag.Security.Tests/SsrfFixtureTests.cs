using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Resilience;
using PrismRag.Knowledge.Contracts;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The SSRF fixture set (threat T4, NFR-SEC-010, WP-9.10): every private, loopback, link-local, metadata, carrier-grade,
/// unique-local and multicast range, in IPv4, IPv6, IPv4-mapped, IPv4-compatible and NAT64 forms, refused by the guard;
/// the literal tricks (decimal, octal, short forms) refused through the guarded handler, which pins what it checked; a
/// redirect to a private address refused; and the URL import of the API refusing the cloud metadata address.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class SsrfFixtureTests(PostgresFixture server)
{
    public static TheoryData<string> Private =>
    [
        "127.0.0.1", "127.255.255.254", "0.0.0.0", "10.0.0.1", "10.255.255.255", "172.16.0.1", "172.31.255.255", "192.168.0.1",
        "192.168.255.255", "169.254.169.254", "169.254.0.1", "100.64.0.1", "100.127.255.254", "192.0.0.8", "198.18.0.1",
        "198.19.255.255", "224.0.0.1", "239.255.255.250", "255.255.255.255",
        "::1", "::", "fe80::1", "fc00::1", "fd12:3456:789a::1", "fec0::1", "ff02::1",
        "::ffff:127.0.0.1", "::ffff:10.0.0.1", "::ffff:169.254.169.254", "::127.0.0.1", "::a9fe:a9fe",
        "64:ff9b::a9fe:a9fe", "64:ff9b::7f00:1", "64:ff9b:1::a00:1", "100::1",
    ];

    public static TheoryData<string> Public => ["1.1.1.1", "8.8.8.8", "93.184.216.34", "2606:4700:4700::1111", "::ffff:8.8.8.8", "64:ff9b::808:808"];

    [Theory]
    [MemberData(nameof(Private))]
    public void A_private_address__is_refused(string address) =>
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeTrue(address);

    [Theory]
    [MemberData(nameof(Public))]
    public void A_public_address__is_allowed(string address) =>
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeFalse(address);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("127.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    public async Task A_loopback_address_in_any_spelling__is_refused_by_the_guarded_client__and_reached_once_allowed(string host)
    {
        await using var target = new RawHttpServer(_ => "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        var address = new Uri($"http://{host}:{target.Port}/");

        var refused = () => ClientOf(new OutboundHttpOptions()).GetStringAsync(address, TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<HttpRequestException>();
        (await ClientOf(new OutboundHttpOptions { AllowPrivateNetworks = true }).GetStringAsync(address, TestContext.Current.CancellationToken)).Should().Be("ok", "the target is reachable, so the refusal is the guard's");
    }

    [Fact]
    public async Task A_redirect_to_a_private_address__is_refused()
    {
        await using var inner = new RawHttpServer(_ => "HTTP/1.1 200 OK\r\nContent-Length: 6\r\nConnection: close\r\n\r\nsecret");
        await using var outer = new RawHttpServer(_ => $"HTTP/1.1 302 Found\r\nLocation: http://localhost:{inner.Port}/latest/meta-data/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("127.0.0.1");

        var following = () => ClientOf(options).GetStringAsync(new Uri($"http://127.0.0.1:{outer.Port}/"), TestContext.Current.CancellationToken);

        await following.Should().ThrowAsync<HttpRequestException>("the redirect's new connection is checked again");
        inner.Requests.Should().Be(0);
    }

    [Fact]
    public async Task The_url_import__refuses_an_internal_address()
    {
        await using var host = await SecurityHost.StartAsync(server);
        var owner = await host.SignUpAsync("importer");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);

        foreach (var url in new[] { "http://169.254.169.254/latest/meta-data/", "http://[::ffff:169.254.169.254]/latest/meta-data/", "http://metadata.google.internal/computeMetadata/v1/", "http://127.0.0.1:5432/", "http://2130706433/", "http://[::1]/" })
        {
            using var response = await owner.SendAsync(HttpMethod.Post, "/api/v1/files:import", new ImportUrlRequest(new Uri(url)), workspace);

            response.IsSuccessStatusCode.Should().BeFalse(url);
            (await SecurityHost.CodeOfAsync(response)).Should().BeOneOf([FileErrorCodes.ImportRefused, FileErrorCodes.ImportFailed], url);
        }
    }

    private static HttpClient ClientOf(OutboundHttpOptions options)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("ssrf").ConfigurePrimaryHttpMessageHandler(() => GuardedHttpClientFactory.CreateHandler(options));
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("ssrf");
    }

    /// <summary>An HTTP server on a loopback port that answers every request with the text given.</summary>
    private sealed class RawHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.IPv6Any, 0);
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task _serving;
        private int _requests;

        public RawHttpServer(Func<string, string> answer)
        {
            _listener.Server.DualMode = true;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serving = ServeAsync(answer);
        }

        public int Port { get; }

        public int Requests => Volatile.Read(ref _requests);

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            _listener.Stop();
            try
            {
                await _serving;
            }
            catch (OperationCanceledException)
            {
            }

            _listener.Dispose();
            _stopping.Dispose();
        }

        private async Task ServeAsync(Func<string, string> answer)
        {
            while (!_stopping.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await _listener.AcceptSocketAsync(_stopping.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    Interlocked.Increment(ref _requests);
                    var buffer = new byte[8192];
                    var read = await client.ReceiveAsync(buffer, _stopping.Token);
                    await client.SendAsync(Encoding.ASCII.GetBytes(answer(Encoding.ASCII.GetString(buffer, 0, read))), _stopping.Token);
                    client.Shutdown(SocketShutdown.Both);
                }
            }
        }
    }
}
