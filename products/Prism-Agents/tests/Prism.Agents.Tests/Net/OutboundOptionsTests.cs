using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Configuration;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: <c>Prism:Agents:Http:Outbound</c> is bound from configuration and validated with the rest of <c>Prism:Agents</c>: finite
/// timeouts (NFR-REL-3), a redirect limit, a positive response limit, host names in the allow-list; no setting turns certificate validation off.</summary>
[Trait("Category", "Unit")]
public sealed class OutboundOptionsTests
{
    [Fact]
    public void The_defaults_are_those_of_design_06_and_valid()
    {
        var options = new OutboundHttpOptions();
        (options.AllowPrivateNetworks, options.RequireTls, options.Timeout, options.ConnectTimeout, options.MaxRedirects, options.MaxResponseBytes)
            .Should().Be((false, true, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), 5, 10L * 1024 * 1024));
        options.AllowedHosts.Should().BeEmpty();
        Errors(new PrismAgentsOptions()).Should().BeEmpty();
    }

    [Fact]
    public void Every_invalid_setting_is_reported_at_once_with_its_key()
    {
        var options = new PrismAgentsOptions();
        var outbound = options.Http.Outbound;
        (outbound.Timeout, outbound.ConnectTimeout, outbound.MaxRedirects, outbound.MaxResponseBytes) = (TimeSpan.Zero, TimeSpan.FromSeconds(1), 21, 0);
        outbound.AllowedHosts = ["ok.example", "", "https://bad/"];
        Errors(options).Select(e => e.Setting).Should().BeEquivalentTo(
            "Prism:Agents:Http:Outbound:Timeout", "Prism:Agents:Http:Outbound:ConnectTimeout", "Prism:Agents:Http:Outbound:MaxRedirects",
            "Prism:Agents:Http:Outbound:MaxResponseBytes", "Prism:Agents:Http:Outbound:AllowedHosts:1", "Prism:Agents:Http:Outbound:AllowedHosts:2");
        Errors(options).Should().OnlyContain(e => e.Code == AgentErrorCodes.ConfigurationInvalid);
    }

    [Fact]
    public void A_timeout_above_ten_minutes_and_a_connection_timeout_above_the_timeout_are_refused()
    {
        var options = new PrismAgentsOptions();
        options.Http.Outbound.Timeout = TimeSpan.FromMinutes(11);
        Errors(options).Should().ContainSingle(e => e.Setting.EndsWith(":Timeout", StringComparison.Ordinal));
        options.Http.Outbound.Timeout = TimeSpan.FromSeconds(5);
        options.Http.Outbound.ConnectTimeout = TimeSpan.FromSeconds(6);
        Errors(options).Should().ContainSingle(e => e.Setting.EndsWith(":ConnectTimeout", StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_section_is_reported()
    {
        var options = new PrismAgentsOptions { Http = null! };
        Errors(options).Should().ContainSingle(e => e.Setting == "Prism:Agents:Http");
        options.Http = new HttpOptions { Outbound = null! };
        Errors(options).Should().ContainSingle(e => e.Setting == "Prism:Agents:Http:Outbound");
    }

    [Fact]
    public void The_section_is_bound_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Http:Outbound:AllowPrivateNetworks"] = "true",
            ["Prism:Agents:Http:Outbound:AllowedHosts:0"] = "ollama.internal",
            ["Prism:Agents:Http:Outbound:RequireTls"] = "false",
            ["Prism:Agents:Http:Outbound:Timeout"] = "00:00:12",
            ["Prism:Agents:Http:Outbound:MaxRedirects"] = "2",
        }).Build();
        var services = new ServiceCollection();
        services.AddPrismAgents(configuration);
        using var provider = services.BuildServiceProvider();
        var outbound = provider.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Http.Outbound;
        (outbound.AllowPrivateNetworks, outbound.RequireTls, outbound.Timeout, outbound.MaxRedirects).Should().Be((true, false, TimeSpan.FromSeconds(12), 2));
        outbound.AllowedHosts.Should().Equal("ollama.internal");
        provider.GetRequiredService<IGuardedHttpClientFactory>().Options.Timeout.Should().Be(TimeSpan.FromSeconds(12));
    }

    [Fact]
    public void No_setting_turns_certificate_validation_off()
    {
        typeof(OutboundHttpOptions).GetProperties().Select(p => p.Name).Should().NotContain(n =>
            n.Contains("Certificate", StringComparison.OrdinalIgnoreCase) || n.Contains("Validat", StringComparison.OrdinalIgnoreCase) || n.Contains("Insecure", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<ConfigurationError> Errors(PrismAgentsOptions options) =>
        [.. PrismAgentsOptionsValidator.Collect(options).Where(e => e.Setting.StartsWith("Prism:Agents:Http", StringComparison.Ordinal))];
}
