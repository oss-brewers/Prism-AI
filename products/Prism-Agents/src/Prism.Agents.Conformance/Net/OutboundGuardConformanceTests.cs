using System.Net;
using AwesomeAssertions;
using Prism.Agents.Security;
using Xunit;

namespace Prism.Agents.Conformance.Net;

/// <summary><c>TCK-GUARD</c>, the suite for an outbound guard (design 06, section 8; SEC-11, NFR-REL-3): every refused vector in IPv4 and IPv6,
/// the mapped and NAT64 forms included, is refused before a connection is made, and every public one is attempted; loopback in any spelling is
/// refused, and reached once allowed; a name that resolves to a refused address is refused, one that resolves to public and refused addresses
/// is reached only at a public one, and one that resolves differently the second time is reached at the address that was checked; a redirect
/// to a refused address is refused, as are redirects beyond the limit; an allowed host passes; plain HTTP is refused when TLS is required, as
/// are credentials in an address and a scheme other than HTTP; every client has the guard's timeout. The vectors are
/// <see cref="OutboundGuardVectors"/>.</summary>
/// <typeparam name="TFixture">The guard's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class OutboundGuardConformanceTests<TFixture>(TFixture fixture)
    where TFixture : IOutboundGuardFixture
{
    /// <summary>The guard's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

#pragma warning disable CA1000 // xUnit reads a theory's data from a static member of the test class.

    /// <summary>The refused vectors and the carrier forms.</summary>
    public static TheoryData<string> Refused => [.. OutboundGuardVectors.Refused, .. OutboundGuardVectors.CarrierForms];

    /// <summary>The public vectors.</summary>
    public static TheoryData<string> Allowed => [.. OutboundGuardVectors.Allowed];

    /// <summary>The spellings of loopback.</summary>
    public static TheoryData<string> LoopbackSpellings => [.. OutboundGuardVectors.LoopbackSpellings];
#pragma warning restore CA1000

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A refused address, written in a URL, is refused by the guard with the reason <see cref="OutboundBlockReason.Address"/>, before any
    /// connection: the port is one no test listens on, and the limits are short, so a guard that connected would fail differently.</summary>
    /// <param name="address">The vector.</param>
    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_refused_address_is_refused_before_a_connection(string address)
    {
        using var client = Client(Plain(), NoResolution);
        var call = async () => await client.GetAsync(new Uri($"http://{Host(address)}:9/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>(address)).Which.Reason.Should().Be(OutboundBlockReason.Address);
    }

    /// <summary>A public address is attempted: the call fails, since nothing answers on the port, and it is not the guard that refused it.</summary>
    /// <param name="address">The vector.</param>
    [Theory]
    [MemberData(nameof(Allowed))]
    public async Task A_public_address_is_attempted_not_refused(string address)
    {
        var options = Plain();
        options.ConnectTimeout = TimeSpan.FromMilliseconds(300);
        options.Timeout = TimeSpan.FromSeconds(2);
        using var client = Client(options, NoResolution);
        var call = async () => await client.GetAsync(new Uri($"http://{Host(address)}:9/"), Ct);
        var thrown = await call.Should().ThrowAsync<Exception>();
        thrown.Which.Should().NotBeOfType<OutboundBlockedException>(address);
    }

    /// <summary>Loopback in any spelling is refused, and the same address is reached once private networks are allowed, so the refusal is the
    /// guard's and not the network's.</summary>
    /// <param name="spelling">The spelling.</param>
    [Theory]
    [MemberData(nameof(LoopbackSpellings))]
    public async Task Loopback_in_any_spelling_is_refused_and_reached_once_allowed(string spelling)
    {
        await using var target = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("ok"));
        var address = new Uri($"http://{spelling}:{target.Port}/");
        using (var refused = Client(Plain()))
        {
            await ((Func<Task>)(() => refused.GetStringAsync(address, Ct))).Should().ThrowAsync<OutboundBlockedException>();
        }

        target.Accepted.Should().Be(0);
        var open = Plain();
        open.AllowPrivateNetworks = true;
        using var allowed = Client(open);
        (await allowed.GetStringAsync(address, Ct)).Should().Be("ok");
    }

    /// <summary>A name that resolves only to refused addresses is refused, after one resolution.</summary>
    [Fact]
    public async Task A_name_that_resolves_to_refused_addresses_is_refused()
    {
        var resolver = new ScriptedResolver(["10.1.2.3", "169.254.169.254"]);
        using var client = Client(Plain(), resolver.ResolveAsync);
        var call = async () => await client.GetAsync(new Uri("http://internal.example.test/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.Address);
        resolver.Calls.Should().Be(1);
    }

    /// <summary>A name that resolves to a refused and a public address is never connected at the refused one.</summary>
    [Fact]
    public async Task A_name_that_resolves_to_refused_and_public_addresses_is_reached_only_at_a_public_one()
    {
        await using var target = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("reached"));
        var resolver = new ScriptedResolver(["127.0.0.1", "93.184.216.34"]);
        var options = Plain();
        options.ConnectTimeout = TimeSpan.FromMilliseconds(500);
        options.Timeout = TimeSpan.FromSeconds(3);
        using var client = Client(options, resolver.ResolveAsync);
        var call = async () => await client.GetStringAsync(new Uri($"http://mixed.example.test:{target.Port}/"), Ct);
        await call.Should().ThrowAsync<Exception>();
        target.Accepted.Should().Be(0, "the loopback address was filtered out");
    }

    /// <summary>A name that resolves to a public address and then to loopback is reached at the public address the guard checked: it is
    /// resolved once, and the connection is made to what was checked, so a rebinding answer is never used.</summary>
    [Fact]
    public async Task A_name_that_resolves_differently_the_second_time_is_reached_at_the_address_checked()
    {
        await using var target = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("rebound"));
        var resolver = new ScriptedResolver(["93.184.216.34"], ["127.0.0.1"]);
        var options = Plain();
        options.ConnectTimeout = TimeSpan.FromMilliseconds(500);
        options.Timeout = TimeSpan.FromSeconds(3);
        using var client = Client(options, resolver.ResolveAsync);
        var call = async () => await client.GetStringAsync(new Uri($"http://rebind.example.test:{target.Port}/"), Ct);
        await call.Should().ThrowAsync<Exception>();
        target.Accepted.Should().Be(0, "the second answer, loopback, was never used");
        resolver.Calls.Should().Be(1, "the name is resolved once for the connection");
    }

    /// <summary>A redirect from an allowed host to a refused address is refused, and the refused address is never reached.</summary>
    [Fact]
    public async Task A_redirect_to_a_refused_address_is_refused()
    {
        await using var inner = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("secret"));
        await using var outer = new LoopbackHttpServer(_ => LoopbackHttpServer.Redirect(OutboundGuardVectors.RedirectTarget.Replace("{port}", inner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)));
        var options = Plain();
        options.AllowedHosts.Add("127.0.0.1");
        using var client = Client(options);
        var call = async () => await client.GetStringAsync(new Uri($"http://127.0.0.1:{outer.Port}/"), Ct);
        await call.Should().ThrowAsync<OutboundBlockedException>("the redirect's new connection is checked again");
        outer.Accepted.Should().Be(1);
        inner.Accepted.Should().Be(0);
    }

    /// <summary>Redirects beyond the limit are refused.</summary>
    [Fact]
    public async Task Redirects_beyond_the_limit_are_refused()
    {
        await using var loop = new LoopbackHttpServer(path => LoopbackHttpServer.Redirect(path + "x"));
        var options = Plain();
        options.AllowedHosts.Add("127.0.0.1");
        options.MaxRedirects = 2;
        using var client = Client(options);
        var call = async () => await client.GetStringAsync(new Uri($"http://127.0.0.1:{loop.Port}/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.Redirects);
        loop.Accepted.Should().Be(3, "the request and two redirects");
    }

    /// <summary>A host on the allow-list is reached although it resolves to loopback.</summary>
    [Fact]
    public async Task An_allowed_host_is_reached()
    {
        await using var target = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("allowed"));
        var options = Plain();
        options.AllowedHosts.Add("service.internal.test");
        using var client = Client(options, new ScriptedResolver(["127.0.0.1"]).ResolveAsync);
        (await client.GetStringAsync(new Uri($"http://service.internal.test:{target.Port}/"), Ct)).Should().Be("allowed");
    }

    /// <summary>Plain HTTP is refused when TLS is required, which is the default, before any connection.</summary>
    [Fact]
    public async Task Plain_http_is_refused_when_TLS_is_required()
    {
        await using var target = new LoopbackHttpServer(_ => LoopbackHttpServer.Ok("plain"));
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("127.0.0.1");
        options.RequireTls.Should().BeTrue("TLS is required by default (NFR-SEC-1)");
        using var client = Client(options);
        var call = async () => await client.GetStringAsync(new Uri($"http://127.0.0.1:{target.Port}/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.TlsRequired);
        target.Accepted.Should().Be(0);
    }

    /// <summary>An address with a user name or a password in it is refused.</summary>
    [Fact]
    public async Task An_address_with_credentials_is_refused()
    {
        using var client = Client(new OutboundHttpOptions(), NoResolution);
        var call = async () => await client.GetAsync(new Uri("https://user:secret@example.org/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.Credentials);
    }

    /// <summary>A scheme other than HTTP and HTTPS is refused.</summary>
    [Fact]
    public async Task A_scheme_other_than_http_is_refused()
    {
        using var client = Client(new OutboundHttpOptions(), NoResolution);
        var call = async () => await client.GetAsync(new Uri("ftp://example.org/file"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.Scheme);
    }

    /// <summary>Every client has the guard's timeout, which is finite (NFR-REL-3).</summary>
    [Fact]
    public void Every_client_has_the_guards_finite_timeout()
    {
        var options = new OutboundHttpOptions { Timeout = TimeSpan.FromSeconds(7) };
        var factory = Fixture.CreateFactory(options);
        using var client = factory.CreateClient("tck-guard");
        client.Timeout.Should().Be(TimeSpan.FromSeconds(7));
        client.Timeout.Should().NotBe(Timeout.InfiniteTimeSpan);
        factory.Options.Should().BeSameAs(options);
    }

    private static OutboundHttpOptions Plain() => new() { RequireTls = false, Timeout = TimeSpan.FromSeconds(5), ConnectTimeout = TimeSpan.FromSeconds(2) };

    private static string Host(string address) => address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;

    private static ValueTask<IPAddress[]> NoResolution(string host, CancellationToken ct) =>
        throw new InvalidOperationException($"The case did not expect the name '{host}' to be resolved.");

    private HttpClient Client(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null) =>
        Fixture.CreateFactory(options, resolve).CreateClient("tck-guard");

    // Answers each resolution with the next list of addresses, the last one repeated, and counts the resolutions.
    private sealed class ScriptedResolver(params string[][] answers)
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref _calls) - 1;
            return ValueTask.FromResult(answers[Math.Min(call, answers.Length - 1)].Select(IPAddress.Parse).ToArray());
        }
    }
}
