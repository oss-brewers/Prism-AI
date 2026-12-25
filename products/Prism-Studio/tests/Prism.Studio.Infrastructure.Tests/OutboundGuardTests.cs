using System.Net;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Infrastructure.Tests;

/// <summary>T2.3: the outbound guard forked from Prism-RAG refuses private, loopback, link-local, metadata and embedded-private addresses unless the
/// host is allowed.</summary>
public sealed class OutboundGuardTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.0.0.1", true)]
    [InlineData("192.0.2.1", true)]
    [InlineData("198.18.0.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("64:ff9b::a9fe:a9fe", true)]
    [InlineData("64:ff9b:1::a00:1", true)]
    [InlineData("100::1", true)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Each_address_is_judged(string address, bool isPrivate) => OutboundGuard.IsPrivate(IPAddress.Parse(address)).Should().Be(isPrivate);

    [Fact]
    public async Task A_host_is_allowed_by_name_or_by_a_closed_deployment()
    {
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("intranet.example");
        var guard = new OutboundGuard(options, (host, _) => ValueTask.FromResult(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("8.8.4.4") }));
        (await guard.CheckAsync("intranet.example", TestContext.Current.CancellationToken)).Should().HaveCount(2);
        (await guard.CheckAsync("mixed.example", TestContext.Current.CancellationToken)).Should().Equal(IPAddress.Parse("8.8.4.4"));
        var blocked = await FluentActions.Awaiting(async () => await guard.CheckAsync("10.9.9.9", TestContext.Current.CancellationToken)).Should().ThrowAsync<OutboundBlockedException>();
        blocked.Which.Host.Should().Be("10.9.9.9");
        new OutboundGuard(new OutboundHttpOptions { AllowPrivateNetworks = true }).Allows("x", IPAddress.Loopback).Should().BeTrue();
    }

    [Fact]
    public async Task An_answer_is_read_within_its_limit()
    {
        using var response = new HttpResponseMessage { Content = new StringContent("abcdef") };
        (await CappedContent.ReadAsStringAsync(response, 4, TestContext.Current.CancellationToken)).Should().Be(("abcd", true));
        using var short_ = new HttpResponseMessage { Content = new StringContent("ab", System.Text.Encoding.Latin1) };
        (await CappedContent.ReadAsStringAsync(short_, 4, TestContext.Current.CancellationToken)).Should().Be(("ab", false));
        using var unknown = new HttpResponseMessage { Content = new StringContent("ab") };
        unknown.Content.Headers.ContentType!.CharSet = "no-such-charset";
        (await CappedContent.ReadAsStringAsync(unknown, 4, TestContext.Current.CancellationToken)).Text.Should().Be("ab");
    }

    [Fact]
    public void The_factory_makes_clients_over_one_guarded_handler()
    {
        using var factory = new GuardedHttpClientFactory(new OutboundHttpOptions { MaxRedirects = 0 });
        using var client = factory.CreateClient();
        client.Timeout.Should().Be(Timeout.InfiniteTimeSpan);
        factory.Options.MaxRedirects.Should().Be(0);
    }
}
