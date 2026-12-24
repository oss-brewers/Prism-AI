using System.Net;
using System.Net.Sockets;
using System.Text;
using Prism.Agents;
using Prism.Agents.Spikes.Net;

// Lifted from Prism-RAG tests/PrismRag.Infrastructure.Tests/Resilience/ProviderResilienceTests.cs: SsrfGuardHandlerTests whole. What changed
// is marked "Spike:". ProviderResilienceTests and ProviderHealthTrackerTests, in the same file, test the model providers' resilience, which
// went to Prism Gateway (decision D14): left behind.
namespace Prism.Agents.Spikes.Net.Tests;

// Spike: "new ProviderHttpOptions" became "new OutboundHttpOptions" in six places, the guard's options now (see SsrfGuard.cs).
[Trait("Category", "Unit")]
public sealed class SsrfGuardHandlerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("2130706433")]
    public void Loopback_private_link_local_metadata_and_their_other_forms__are_private(string address) =>
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeTrue();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void A_public_address__is_allowed(string address)
    {
        SsrfGuard.IsPrivate(IPAddress.Parse(address)).Should().BeFalse();
        new SsrfGuard(new OutboundHttpOptions()).Allows("models.example.com", IPAddress.Parse(address)).Should().BeTrue();
    }

    [Fact]
    public void The_allow_list_and_the_switch__let_private_hosts_through()
    {
        var listed = new OutboundHttpOptions();
        listed.AllowedHosts.Add("ollama");

        new SsrfGuard(listed).Allows("OLLAMA", IPAddress.Parse("10.0.0.5")).Should().BeTrue();
        new SsrfGuard(listed).Allows("other", IPAddress.Parse("10.0.0.5")).Should().BeFalse();
        new SsrfGuard(new OutboundHttpOptions { AllowPrivateNetworks = true }).Allows("any", IPAddress.Loopback).Should().BeTrue();
    }

    [Fact]
    public async Task A_request_to_a_private_address__is_refused_before_it_connects()
    {
        using var server = new OneShotServer(HttpStatusCode.OK);
        using var handler = new SsrfGuard(new OutboundHttpOptions()).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        server.Accepted.Should().Be(0);
    }

    [Fact]
    public async Task An_allowed_host__is_reached__and_a_redirect_from_it_to_a_private_address_is_refused()
    {
        using var target = new OneShotServer(HttpStatusCode.OK);
        using var redirecting = new OneShotServer(HttpStatusCode.Redirect, $"http://localhost:{target.Port}/");
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("127.0.0.1");
        using var handler = new SsrfGuard(options).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{redirecting.Port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        redirecting.Accepted.Should().Be(1, "the allowed host was reached");
        target.Accepted.Should().Be(0, "the redirect to a private address was refused");
    }

    [Fact]
    public async Task A_host_whose_allowed_addresses_all_refuse__fails_with_the_connection_error()
    {
        int port;
        using (var closed = new OneShotServer(HttpStatusCode.OK))
        {
            port = closed.Port;
        }

        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("localhost");
        using var handler = new SsrfGuard(options).CreatePrimaryHandler();
        using var client = new HttpClient(handler);

        var calling = () => client.GetAsync(new Uri($"http://localhost:{port}/"), Cancellation);

        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<SocketException>();
    }

    /// <summary>A loopback server that answers each connection with one status, and counts the connections.</summary>
    private sealed class OneShotServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _accepted;

        public OneShotServer(HttpStatusCode status, string? location = null)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _accepted);
                    var stream = connection.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token)))
                    {
                    }

                    var head = $"HTTP/1.1 {(int)status} Scripted\r\nContent-Length: 0\r\nConnection: close\r\n{(location is null ? string.Empty : $"Location: {location}\r\n")}\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Accepted => Volatile.Read(ref _accepted);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _listener.Dispose();
            _stop.Dispose();
        }
    }
}
