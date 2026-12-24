using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: the outbound guard (design 06, section 8; SEC-11), with Prism-RAG's <c>SsrfGuardHandlerTests</c> lifted (its options type is
/// the guard's own, and a refusal is an <see cref="OutboundBlockedException"/>, no longer a port exception inside the handler's error), and the
/// checks the design adds: the scheme, TLS, credentials in an address, no proxy, no automatic redirect, TLS 1.2 or later.</summary>
[Trait("Category", "Unit")]
public sealed class OutboundGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
    public void Loopback_private_link_local_metadata_and_their_other_forms_are_not_public(string address) =>
        PublicAddress.IsPublic(IPAddress.Parse(address)).Should().BeFalse();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void A_public_address_is_allowed(string address)
    {
        PublicAddress.IsPublic(IPAddress.Parse(address)).Should().BeTrue();
        new OutboundGuard(new OutboundHttpOptions()).Allows("models.example.com", IPAddress.Parse(address)).Should().BeTrue();
    }

    [Fact]
    public void The_allow_list_and_the_switch_let_private_hosts_through()
    {
        var listed = new OutboundHttpOptions { AllowedHosts = ["ollama", "service.internal.", " "] };
        new OutboundGuard(listed).Allows("OLLAMA", IPAddress.Parse("10.0.0.5")).Should().BeTrue("host names are compared without regard to case");
        new OutboundGuard(listed).Allows("service.internal", IPAddress.Parse("10.0.0.5")).Should().BeTrue("a trailing dot names the same host");
        new OutboundGuard(listed).Allows("other", IPAddress.Parse("10.0.0.5")).Should().BeFalse();
        new OutboundGuard(new OutboundHttpOptions { AllowPrivateNetworks = true }).Allows("any", IPAddress.Loopback).Should().BeTrue();
    }

    [Fact]
    public async Task A_request_to_a_private_address_is_refused_before_it_connects()
    {
        using var server = new OneShotServer(HttpStatusCode.OK);
        using var client = Client(new OutboundHttpOptions { RequireTls = false });
        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct);
        var refused = (await calling.Should().ThrowAsync<OutboundBlockedException>()).Which;
        (refused.Reason, refused.Host, refused.Error.Code, refused.Error.Retryable).Should().Be((OutboundBlockReason.Address, "127.0.0.1", AgentErrorCodes.OutboundBlocked, false));
        refused.Message.Should().Contain("Prism:Agents:Http:Outbound:AllowedHosts");
        server.Accepted.Should().Be(0);
    }

    [Fact]
    public async Task An_allowed_host_is_reached_and_a_redirect_from_it_to_a_private_address_is_refused()
    {
        using var target = new OneShotServer(HttpStatusCode.OK);
        using var redirecting = new OneShotServer(HttpStatusCode.Redirect, $"http://localhost:{target.Port}/");
        using var client = Client(new OutboundHttpOptions { RequireTls = false, AllowedHosts = ["127.0.0.1"] });
        var calling = () => client.GetAsync(new Uri($"http://127.0.0.1:{redirecting.Port}/"), Ct);
        (await calling.Should().ThrowAsync<OutboundBlockedException>()).Which.Host.Should().Be("localhost");
        redirecting.Accepted.Should().Be(1, "the allowed host was reached");
        target.Accepted.Should().Be(0, "the redirect to a private address was refused");
    }

    [Fact]
    public async Task A_host_whose_allowed_addresses_all_refuse_fails_with_the_connection_error()
    {
        int port;
        using (var closed = new OneShotServer(HttpStatusCode.OK))
        {
            port = closed.Port;
        }

        using var client = Client(new OutboundHttpOptions { RequireTls = false, AllowedHosts = ["localhost"] });
        var calling = () => client.GetAsync(new Uri($"http://localhost:{port}/"), Ct);
        (await calling.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<SocketException>();
    }

    [Fact]
    public async Task An_allowed_address_is_reached_and_answers()
    {
        using var server = new OneShotServer(HttpStatusCode.OK, body: "hello");
        using var client = Client(new OutboundHttpOptions { RequireTls = false, AllowPrivateNetworks = true });
        (await client.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct)).Should().Be("hello");
    }

    [Theory]
    [InlineData("ftp://example.org/", OutboundBlockReason.Scheme)]
    [InlineData("file:///etc/passwd", OutboundBlockReason.Scheme)]
    [InlineData("http://example.org/", OutboundBlockReason.TlsRequired)]
    [InlineData("https://user:secret@example.org/", OutboundBlockReason.Credentials)]
    [InlineData("https://user@example.org/", OutboundBlockReason.Credentials)]
    public void An_address_is_checked_for_its_scheme_TLS_and_credentials(string address, OutboundBlockReason reason)
    {
        var check = () => new OutboundGuard(new OutboundHttpOptions()).CheckUri(new Uri(address));
        var refused = check.Should().Throw<OutboundBlockedException>().Which;
        refused.Reason.Should().Be(reason);
        refused.Message.Should().NotContain("secret", "no credential is repeated");
    }

    [Fact]
    public void An_address_that_is_not_absolute_is_refused_and_plain_http_passes_when_TLS_is_not_required()
    {
        var guard = new OutboundGuard(new OutboundHttpOptions());
        guard.Invoking(g => g.CheckUri(null)).Should().Throw<OutboundBlockedException>().Which.Reason.Should().Be(OutboundBlockReason.NotAbsolute);
        guard.Invoking(g => g.CheckUri(new Uri("/relative", UriKind.Relative))).Should().Throw<OutboundBlockedException>().Which.Host.Should().BeEmpty();
        new OutboundGuard(new OutboundHttpOptions { RequireTls = false }).Invoking(g => g.CheckUri(new Uri("http://example.org/"))).Should().NotThrow();
        guard.Invoking(g => g.CheckUri(new Uri("https://example.org/"))).Should().NotThrow();
    }

    [Fact]
    public void The_handler_uses_no_proxy_follows_no_redirect_itself_and_offers_TLS_12_or_later_with_validation_on()
    {
        using var handler = new OutboundGuard(new OutboundHttpOptions { ConnectTimeout = TimeSpan.FromSeconds(3) }).CreateHandler();
        (handler.UseProxy, handler.AllowAutoRedirect, handler.UseCookies, handler.ConnectTimeout).Should().Be((false, false, false, TimeSpan.FromSeconds(3)));
        handler.SslOptions.EnabledSslProtocols.Should().Be(SslProtocols.Tls12 | SslProtocols.Tls13);
        handler.SslOptions.RemoteCertificateValidationCallback.Should().BeNull("no setting turns certificate validation off (NFR-SEC-1)");
        handler.ConnectCallback.Should().NotBeNull();
    }

    [Fact]
    public async Task A_name_is_resolved_by_the_resolver_once_and_refused_when_every_address_is_private()
    {
        var calls = 0;
        var guard = new OutboundGuard(new OutboundHttpOptions(), (_, _) => { calls++; return ValueTask.FromResult(new[] { IPAddress.Parse("10.0.0.1"), IPAddress.Parse("fd00::1") }); });
        using var handler = guard.CreateHandler();
        using var client = new HttpMessageInvoker(new OutboundRequestHandler(guard) { InnerHandler = handler });
        var calling = () => client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://intranet.example.test/"), Ct);
        (await calling.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.Address);
        calls.Should().Be(1);
    }

    private static HttpClient Client(OutboundHttpOptions options) => new GuardedHttpClientFactory(options).CreateClient("test");
}
