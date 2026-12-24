using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: the factory of guarded clients (design 06, section 8): <c>AddPrismAgents</c> registers it so that a host's own wins; its
/// clients carry the guard's timeout and user agent, buffer at most the response limit, share one handler that disposing of a client does not
/// close, and are built over the guard's handler rather than the host's client factory, so that no resilience a host adds to every named
/// client retries a call.</summary>
[Trait("Category", "Component")]
public sealed class GuardedHttpClientFactoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AddPrismAgents_registers_the_factory_and_a_hosts_own_wins()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        using (var provider = services.BuildServiceProvider())
        {
            provider.GetRequiredService<IGuardedHttpClientFactory>().Should().BeOfType<GuardedHttpClientFactory>();
        }

        var mine = Substitute.For<IGuardedHttpClientFactory>();
        var hosted = new ServiceCollection();
        hosted.AddSingleton(mine);
        hosted.AddPrismAgents();
        using var withMine = hosted.BuildServiceProvider();
        withMine.GetRequiredService<IGuardedHttpClientFactory>().Should().BeSameAs(mine);
    }

    [Fact]
    public async Task A_client_has_the_guards_timeout_and_user_agent_and_shares_a_handler_disposing_does_not_close()
    {
        using var server = new OneShotServer(HttpStatusCode.OK, body: "fine");
        using var factory = new GuardedHttpClientFactory(new OutboundHttpOptions { RequireTls = false, AllowPrivateNetworks = true, Timeout = TimeSpan.FromSeconds(9) });
        using (var first = factory.CreateClient("first"))
        {
            first.Timeout.Should().Be(TimeSpan.FromSeconds(9));
            first.DefaultRequestHeaders.UserAgent.ToString().Should().Be(GuardedHttpClientFactory.UserAgent);
            (await first.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct)).Should().Be("fine");
        }

        using var second = factory.CreateClient("second");
        (await second.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct)).Should().Be("fine", "disposing of a client leaves the shared handler open");
        factory.Invoking(f => f.CreateClient(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task An_answer_above_the_response_limit_is_not_buffered()
    {
        using var server = new OneShotServer(HttpStatusCode.OK, body: new string('x', 4096));
        using var factory = new GuardedHttpClientFactory(new OutboundHttpOptions { RequireTls = false, AllowPrivateNetworks = true, MaxResponseBytes = 1024 });
        using var client = factory.CreateClient("limited");
        client.MaxResponseContentBufferSize.Should().Be(1024);
        var call = async () => await client.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct);
        await call.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task A_guarded_client_needs_no_client_factory_of_the_hosts_and_sends_a_failed_call_once()
    {
        using var server = new OneShotServer(HttpStatusCode.ServiceUnavailable);
        var services = new ServiceCollection();
        services.AddPrismAgents(o => { o.Http.Outbound.RequireTls = false; o.Http.Outbound.AllowPrivateNetworks = true; });
        services.Should().NotContain(d => d.ServiceType.Name == "IHttpClientFactory", "no handler a host adds to its named clients can reach a guarded client");
        await using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IGuardedHttpClientFactory>().CreateClient("tool");
        using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        server.Accepted.Should().Be(1, "the call is sent once");
    }
}
