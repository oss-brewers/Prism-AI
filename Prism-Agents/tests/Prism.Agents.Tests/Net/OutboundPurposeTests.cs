using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Configuration;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-9.4, findings R-16 and R-18: an allow-list per purpose, so that a destination of the operator's (an executor, an MCP server on the
/// deployment's network) is reachable by the clients of its purpose and by no client of a destination a model or a tenant chose; and plain http
/// as a connection's own opt-in, to its own host, while every other client of the guard needs TLS.</summary>
[Trait("Category", "Unit")]
public sealed class OutboundPurposeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_hosts_of_a_purpose_are_those_of_every_purpose_with_those_listed_for_the_purpose_and_its_family()
    {
        var options = new OutboundHttpOptions
        {
            AllowedHosts = ["ollama.internal."],
            AllowedHostsByPurpose =
            {
                ["sandbox"] = ["executor.internal"],
                ["mcp"] = ["mcp.internal"],
                ["mcp:orders"] = ["orders.internal", " "],
            },
        };

        options.AllowedHostsFor("sandbox:remote").Should().BeEquivalentTo("ollama.internal", "executor.internal");
        options.AllowedHostsFor("mcp:orders").Should().BeEquivalentTo("ollama.internal", "mcp.internal", "orders.internal");
        options.AllowedHostsFor("mcp:billing").Should().BeEquivalentTo("ollama.internal", "mcp.internal");
        options.AllowedHostsFor("http_fetch").Should().BeEquivalentTo(["ollama.internal"], "http_fetch reaches no host listed for another purpose");
        options.AllowedHostsFor("SANDBOX:remote").Should().Contain("executor.internal", "a purpose is compared without regard to case");
        options.Invoking(o => o.AllowedHostsFor(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task A_host_listed_for_one_purpose_is_reached_by_its_clients_and_refused_to_every_other_from_the_same_factory()
    {
        using var server = new OneShotServer(HttpStatusCode.OK, body: "executor");
        using var factory = new GuardedHttpClientFactory(new OutboundHttpOptions { RequireTls = false, AllowedHostsByPurpose = { ["sandbox"] = ["127.0.0.1"] } });
        var address = new Uri($"http://127.0.0.1:{server.Port}/");
        using var sandbox = factory.CreateClient("sandbox:remote");
        using var fetch = factory.CreateClient("http_fetch");

        (await sandbox.GetStringAsync(address, Ct)).Should().Be("executor");
        var refused = await FluentActions.Awaiting(() => fetch.GetAsync(address, Ct)).Should().ThrowAsync<OutboundBlockedException>();

        refused.Which.Reason.Should().Be(OutboundBlockReason.Address, "the host is the sandbox's, and no connection of the sandbox's pool is lent to another purpose");
        refused.Which.Message.Should().Contain("AllowedHostsByPurpose");
        server.Accepted.Should().Be(1, "only the sandbox's client reached the server");
    }

    [Fact]
    public async Task Plain_http_is_a_connections_own_opt_in_to_its_own_host_and_no_other_client_or_redirect_gains_it()
    {
        using var target = new OneShotServer(HttpStatusCode.OK, body: "elsewhere");
        using var server = new OneShotServer(HttpStatusCode.OK, body: "executor");
        using var redirecting = new OneShotServer(HttpStatusCode.Redirect, $"http://localhost:{target.Port}/");
        using var factory = new GuardedHttpClientFactory(new OutboundHttpOptions { AllowPrivateNetworks = true });
        using var plain = factory.CreateClient("sandbox:remote", new OutboundClientOptions { PlainHttpHosts = ["127.0.0.1"] });
        using var other = factory.CreateClient("http_fetch");

        (await plain.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct)).Should().Be("executor", "TLS is required, and this connection allows plain http to its own host");
        var refused = await FluentActions.Awaiting(() => other.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), Ct)).Should().ThrowAsync<OutboundBlockedException>();
        var redirected = await FluentActions.Awaiting(() => plain.GetAsync(new Uri($"http://127.0.0.1:{redirecting.Port}/"), Ct)).Should().ThrowAsync<OutboundBlockedException>();

        refused.Which.Reason.Should().Be(OutboundBlockReason.TlsRequired, "another client of the same guard still needs TLS");
        redirected.Which.Reason.Should().Be(OutboundBlockReason.TlsRequired, "a redirect to another host needs TLS");
        redirected.Which.Host.Should().Be("localhost");
        target.Accepted.Should().Be(0);
    }

    [Fact]
    public void A_factory_that_cannot_allow_plain_http_refuses_the_opt_in_rather_than_ignore_it()
    {
        var factory = new OnlyPurposes();

        using var none = ((IGuardedHttpClientFactory)factory).CreateClient("mcp:orders", new OutboundClientOptions());
        var plain = () => ((IGuardedHttpClientFactory)factory).CreateClient("mcp:orders", new OutboundClientOptions { PlainHttpHosts = ["mcp.internal"] });

        factory.Purposes.Should().Equal("mcp:orders");
        plain.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void A_tenants_model_endpoint_is_judged_by_the_hosts_of_every_purpose_and_of_the_purpose_model_alone()
    {
        var options = Options.Create(new PrismAgentsOptions());
        options.Value.Http.Outbound.AllowedHostsByPurpose["sandbox"] = ["executor.internal"];
        options.Value.Http.Outbound.AllowedHostsByPurpose[OutboundEndpointGuard.Purpose] = ["ollama.internal"];
        var guard = new OutboundEndpointGuard(options);

        guard.CheckAddress("acme", new Uri("https://ollama.internal/"), IPAddress.Parse("10.0.0.7")).Allowed.Should().BeTrue();
        guard.CheckAddress("acme", new Uri("https://executor.internal/"), IPAddress.Parse("10.0.0.8")).Allowed.Should().BeFalse("the executor is the sandbox's, not a tenant's model endpoint");
    }

    [Fact]
    public void The_allow_lists_of_each_purpose_are_bound_from_configuration_and_checked_with_their_keys()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Http:Outbound:AllowedHostsByPurpose:sandbox:0"] = "executor.internal",
            ["Prism:Agents:Http:Outbound:AllowedHostsByPurpose:mcp:0"] = "mcp.internal",
        }).Build();
        var services = new ServiceCollection();
        services.AddPrismAgents(configuration);
        using var provider = services.BuildServiceProvider();
        var outbound = provider.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Http.Outbound;

        outbound.AllowedHostsFor("sandbox:remote").Should().Equal("executor.internal");
        outbound.AllowedHostsFor("mcp:orders").Should().Equal("mcp.internal");
        var invalid = new PrismAgentsOptions();
        invalid.Http.Outbound.AllowedHostsByPurpose["sandbox"] = ["executor.internal", "https://bad/"];
        invalid.Http.Outbound.AllowedHostsByPurpose[" "] = ["x.internal"];
        PrismAgentsOptionsValidator.Collect(invalid).Select(e => e.Setting).Should().BeEquivalentTo(
            "Prism:Agents:Http:Outbound:AllowedHostsByPurpose:sandbox:1", "Prism:Agents:Http:Outbound:AllowedHostsByPurpose: ");
    }

    // A factory of a host's own that knows nothing of a connection's opt-ins: the interface's default refuses them.
    private sealed class OnlyPurposes : IGuardedHttpClientFactory
    {
        public List<string> Purposes { get; } = [];

        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose)
        {
            Purposes.Add(purpose);
#pragma warning disable RS0030 // A stand-in client that is never sent.
            return new HttpClient();
#pragma warning restore RS0030
        }
    }
}
