using Prism.Agents.Configuration;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: the settings of the in-process host, <c>Prism:Agents:RunHost:InProcess</c>, are validated with the rest when the host starts
/// (design 01, section 7), each failure naming its key and the fix.</summary>
[Trait("Category", "Unit")]
public sealed class RunHostOptionsValidationTests
{
    [Fact]
    public void The_defaults_are_valid()
    {
        RunHostOptionsValidator.Collect(new RunHostOptions(), RunHostOptionsValidator.Section).Should().BeEmpty();
        var defaults = new InProcessRunHostOptions();
        (defaults.EventLogCapacity, defaults.FinishedRetention, defaults.ReaderBufferCapacity, defaults.MaxAttempts, defaults.RetryDelay, defaults.HostInstance)
            .Should().Be((10_000, TimeSpan.FromMinutes(5), 1_024, 3, TimeSpan.FromSeconds(1), (string?)null));
    }

    [Fact]
    public void Every_invalid_setting_is_reported_at_once_with_its_key()
    {
        var options = new PrismAgentsOptions();
        options.RunHost.InProcess = new InProcessRunHostOptions
        {
            EventLogCapacity = 0,
            ReaderBufferCapacity = -1,
            MaxAttempts = 0,
            FinishedRetention = TimeSpan.Zero,
            RetryDelay = TimeSpan.FromSeconds(-1),
            HostInstance = " ",
        };

        var errors = PrismAgentsOptionsValidator.Collect(options);

        errors.Select(e => e.Setting).Should().BeEquivalentTo(
            "Prism:Agents:RunHost:InProcess:EventLogCapacity", "Prism:Agents:RunHost:InProcess:ReaderBufferCapacity", "Prism:Agents:RunHost:InProcess:MaxAttempts",
            "Prism:Agents:RunHost:InProcess:FinishedRetention", "Prism:Agents:RunHost:InProcess:RetryDelay", "Prism:Agents:RunHost:InProcess:HostInstance");
        errors.Should().OnlyContain(e => e.Code == AgentErrorCodes.ConfigurationInvalid && e.Fix.Length > 0);
    }

    [Fact]
    public void An_empty_section_is_reported()
    {
        RunHostOptionsValidator.Collect(null, RunHostOptionsValidator.Section).Should().ContainSingle().Which.Setting.Should().Be(RunHostOptionsValidator.Section);
        RunHostOptionsValidator.Collect(new RunHostOptions { InProcess = null! }, RunHostOptionsValidator.Section).Should().ContainSingle()
            .Which.Setting.Should().Be("Prism:Agents:RunHost:InProcess");
    }
}
