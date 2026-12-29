using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Agents.Application;

namespace PrismRag.Agents.Tests;

/// <summary>
/// The settings of the Agents module (WP-6.4, WP-8.10): each one out of its range is refused, naming its section, so that
/// a host does not start with a history budget below zero, lifetimes of nothing, or a schedule runner that cannot run.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AgentsSettingsTests
{
    private static ServiceProvider Services(string key, string value)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        return new ServiceCollection()
            .AddLogging()
            .AddSingleton(configuration)
            .AddAgentsModule(configuration)
            .BuildServiceProvider();
    }

    [Theory]
    [InlineData("Prism:Rag:Agents:HistoryTokenBudget", "-1")]
    [InlineData("Prism:Rag:Agents:AttachmentLifetime", "00:00:00")]
    [InlineData("Prism:Rag:Agents:MaximumAttachmentBytes", "0")]
    [InlineData("Prism:Rag:Agents:RetentionInterval", "00:00:00")]
    public void A_module_setting_out_of_range__is_refused(string key, string value)
    {
        using var services = Services(key, value);

        var read = () => services.GetRequiredService<IOptions<AgentsOptions>>().Value;

        read.Should().Throw<OptionsValidationException>().WithMessage("*Prism:Rag:Agents*");
    }

    [Theory]
    [InlineData("Prism:Rag:Agents:Schedules:PollInterval", "00:00:00")]
    [InlineData("Prism:Rag:Agents:Schedules:PollInterval", "00:02:00")]
    [InlineData("Prism:Rag:Agents:Schedules:Grace", "00:00:01")]
    [InlineData("Prism:Rag:Agents:Schedules:Lease", "00:00:00")]
    [InlineData("Prism:Rag:Agents:Schedules:Batch", "0")]
    public void A_schedule_runner_setting_out_of_range__is_refused(string key, string value)
    {
        using var services = Services(key, value);

        var read = () => services.GetRequiredService<IOptions<ScheduleRunnerOptions>>().Value;

        read.Should().Throw<OptionsValidationException>().WithMessage("*Prism:Rag:Agents:Schedules*");
    }

    [Fact]
    public void The_defaults__are_in_range()
    {
        using var services = Services("Prism:Rag:Agents:HistoryTokenBudget", "0");

        services.GetRequiredService<IOptions<AgentsOptions>>().Value.HistoryTokenBudget.Should().Be(0);
        services.GetRequiredService<IOptions<ScheduleRunnerOptions>>().Value.Batch.Should().BePositive();
    }
}
