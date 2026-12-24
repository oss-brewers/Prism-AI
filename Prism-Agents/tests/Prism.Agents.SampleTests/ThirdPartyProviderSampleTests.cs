namespace Prism.Agents.SampleTests;

/// <summary>WP-8.9, completing WP-1.4's sample (MDL-3): an agent runs on a provider that a third party registered with Prism Gateway, with no
/// change in Prism-Agents; the gateway reports the provider's model, its usage and its attempts in the run's result.</summary>
[Trait("Category", "Samples")]
public sealed class ThirdPartyProviderSampleTests
{
    [Fact]
    public async Task An_agent_runs_on_a_provider_a_third_party_registered_with_the_gateway()
    {
        var output = (await Samples.RunAsync("ThirdPartyProvider")).Succeeded();

        output.Should().Be("Completed: Hello, parrot.\nModel parrot/parrot-1: 3 tokens in, 3 out, 1 attempt(s).\n");
    }
}
