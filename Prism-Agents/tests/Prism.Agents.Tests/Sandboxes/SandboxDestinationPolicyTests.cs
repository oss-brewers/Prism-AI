using Prism.Agents.Configuration;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.3: no destination the deployment lists can open the host, the engine, the database or a metadata address to a sandbox
/// (design 10, section 5; SBX-5): a loopback name or an address the outbound guard refuses is refused when the settings are read; a name that
/// resolves into those ranges is refused by the provider's proxy when a sandbox starts.</summary>
[Trait("Category", "Unit")]
public sealed class SandboxDestinationPolicyTests
{
    [Theory]
    [InlineData("localhost:80")]
    [InlineData("api.localhost:443")]
    [InlineData("127.0.0.1:5432")]
    [InlineData("10.0.0.5:443")]
    [InlineData("169.254.169.254:80")]
    [InlineData("[::1]:443")]
    [InlineData("[::ffff:8.8.8.8]:443")]
    public void A_destination_that_is_not_public_is_refused(string destination)
    {
        var errors = SandboxOptionsValidator.Collect(new SandboxOptions { AllowedDestinations = [destination] }, SandboxOptionsValidator.Section).ToList();
        errors.Should().ContainSingle().Which.Should().Match<ConfigurationError>(e => e.Setting == SandboxOptionsValidator.Section + ":AllowedDestinations:0"
            && e.Message.Contains("not public", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pypi.org:443")]
    [InlineData("8.8.8.8:53")]
    [InlineData("[2606:4700:4700::1111]:443")]
    public void A_public_destination_is_accepted(string destination) =>
        SandboxOptionsValidator.Collect(new SandboxOptions { AllowedDestinations = [destination] }, SandboxOptionsValidator.Section).Should().BeEmpty();
}
