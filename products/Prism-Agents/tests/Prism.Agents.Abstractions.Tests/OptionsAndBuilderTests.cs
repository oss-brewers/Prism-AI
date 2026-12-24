using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-0.3: the defaults of the options are the design's, and the builder replaces the clock.</summary>
[Trait("Category", "Unit")]
public sealed class OptionsAndBuilderTests
{
    [Fact]
    public void The_default_limits_are_those_of_design_04_section_6_and_below_their_ceiling()
    {
        var limits = new LimitsOptions();
        (limits.MaxSteps, limits.MaxTokens, limits.MaxCost, limits.MaxActiveTime).Should().Be((25, 200_000L, (decimal?)null, TimeSpan.FromMinutes(10)));
        (limits.MaxToolCallsPerStep, limits.MaxParallelToolCalls, limits.MaxDepth, limits.MaxAgents, limits.RepeatedCallLimit, limits.MaxOutputRepairs)
            .Should().Be((16, 4, 3, 8, 3, 2));
        limits.Ceiling.MaxSteps.Should().BeGreaterThan(limits.MaxSteps);
        limits.Ceiling.MaxCost.Should().BeNull();
    }

    [Fact]
    public void Tenancy_defaults_to_a_resolver_and_can_be_made_single_tenant()
    {
        var tenancy = new TenancyOptions();
        tenancy.Mode.Should().Be(TenancyMode.Resolver);
        (tenancy.DefaultTenant, tenancy.DeletionGrace, tenancy.DeletionDeadline).Should().Be(("default", TimeSpan.FromDays(7), TimeSpan.FromDays(30)));
        tenancy.SingleTenant().Should().BeSameAs(tenancy);
        tenancy.Mode.Should().Be(TenancyMode.SingleTenant);
        tenancy.SingleTenant("acme").DefaultTenant.Should().Be("acme");
        PrismAgentsOptions.SectionName.Should().Be("Prism:Agents");
        new PrismAgentsOptions().Tenancy.Should().NotBeNull();
    }

    [Fact]
    public void The_builder_replaces_the_clock_with_the_host_s()
    {
        var services = new ServiceCollection().AddSingleton(TimeProvider.System);
        var clock = new FakeTimeProvider();
        var builder = new PrismAgentsBuilder(services);
        builder.UseTimeProvider(clock).Should().BeSameAs(builder);
        builder.Services.Should().BeSameAs(services);
        services.BuildServiceProvider().GetRequiredService<TimeProvider>().Should().BeSameAs(clock);
        services.Count(d => d.ServiceType == typeof(TimeProvider)).Should().Be(1);
    }

    [Fact]
    public void The_builder_refuses_nulls()
    {
        var noServices = () => new PrismAgentsBuilder(null!);
        noServices.Should().Throw<ArgumentNullException>();
        var noClock = () => new PrismAgentsBuilder(new ServiceCollection()).UseTimeProvider(null!);
        noClock.Should().Throw<ArgumentNullException>();
    }
}
