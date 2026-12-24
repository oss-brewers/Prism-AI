using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Prism.Agents.Sandbox.Remote.Tests.RemoteRig;

namespace Prism.Agents.Sandbox.Remote.Tests;

/// <summary>WP-9.5: the checks of Prism-RAG's <c>RemoteSandboxEdgeTests</c> (<c>tests/PrismRag.Plugins.Sandbox.Tests/SandboxEdgeTests.cs</c>, at
/// <c>aa0e3ad7</c>) that the shipped tests did not hold, on the shipped provider: an executor that cannot be reached is a transient port error and
/// the provider is unhealthy; an address that is not http or https is refused. Prism-RAG refuses a missing address when it executes; the shipped
/// options refuse it when the host starts (<c>RemoteSandboxTests</c>). The parity record, <c>records/wp-9.5-prism-rag-parity.md</c>, maps every
/// other case.</summary>
[Trait("Category", "Component")]
public sealed class RemoteSandboxExtractionParityTests
{
    [Fact]
    public async Task An_executor_that_cannot_be_reached_is_a_transient_failure_and_the_provider_is_unhealthy()
    {
        using var provider = Provider(new Uri("http://127.0.0.1:1/"));

        var probe = async () => await provider.ProbeIsolationAsync(Ct);

        (await probe.Should().ThrowAsync<TransientPortException>()).Which.Message.Should().Contain("could not be reached");
        (await provider.CheckHealthAsync(Ct)).Healthy.Should().BeFalse();
    }

    [Fact]
    public async Task An_address_that_is_not_http_or_https_is_refused_when_the_host_starts()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Remote:Url"] = "ftp://executor.internal/",
            ["Prism:Agents:Sandbox:Remote:TokenSecret"] = TokenSecret,
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton(Secrets());
        services.AddPrismAgents(_ => { }).AddRemoteSandbox(configuration);
        await using var built = services.BuildServiceProvider();

        var resolve = () => built.GetRequiredService<IOptions<RemoteSandboxOptions>>().Value;

        resolve.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("Url");
    }
}
