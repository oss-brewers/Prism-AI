using CsCheck;
using Prism.Agents.Definition;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.1: the limits of a run (design 04, section 6; AGT-4).</summary>
[Trait("Category", "Unit")]
public sealed class RunLimitsTests
{
    [Fact]
    public void The_defaults_are_the_designs()
    {
        var limits = RunLimits.Default;
        (limits.MaxSteps, limits.MaxTokens, limits.MaxCost, limits.MaxActiveTime, limits.MaxToolCallsPerStep, limits.MaxParallelToolCalls).Should()
            .Be((25, 200_000L, (decimal?)null, TimeSpan.FromMinutes(10), 16, 4));
        (limits.MaxDepth, limits.MaxAgents, limits.RepeatedCallLimit, limits.MaxOutputRepairs).Should().Be((3, 8, 3, 2));
        RunLimits.FromOptions(new RunLimitsOptions()).Should().Be(limits, "the settings' defaults are the record's");
        RunLimits.FromOptions(new LimitsOptions().Ceiling).MaxSteps.Should().Be(200);
    }

    [Fact]
    public void The_ceiling_narrows_a_definitions_limits_and_never_widens_them()
    {
        var limits = RunLimits.Default with { MaxSteps = 50, MaxCost = 2m };
        var ceiling = RunLimits.Default with { MaxSteps = 30, MaxTokens = 1_000_000, MaxCost = 1m, MaxActiveTime = TimeSpan.FromMinutes(5) };
        var narrowed = limits.NarrowTo(ceiling);
        (narrowed.MaxSteps, narrowed.MaxTokens, narrowed.MaxCost, narrowed.MaxActiveTime).Should().Be((30, 200_000L, 1m, TimeSpan.FromMinutes(5)));
        (RunLimits.Default with { MaxCost = null }).NarrowTo(ceiling).MaxCost.Should().Be(1m, "a cost ceiling applies where the limits set none");
        RunLimits.Default.NarrowTo(RunLimits.Default with { MaxCost = null }).MaxCost.Should().BeNull();

        Gen.Int[1, 1000].Select(Gen.Int[1, 1000], Gen.Long[1, 10_000_000], Gen.Long[1, 10_000_000]).Sample((steps, top, tokens, topTokens) =>
        {
            var result = (RunLimits.Default with { MaxSteps = steps, MaxTokens = tokens }).NarrowTo(RunLimits.Default with { MaxSteps = top, MaxTokens = topTokens });
            return result.MaxSteps == Math.Min(steps, top) && result.MaxTokens == Math.Min(tokens, topTokens);
        });
    }

    [Theory]
    [InlineData(nameof(RunLimits.MaxSteps), 0)]
    [InlineData(nameof(RunLimits.MaxSteps), -1)]
    [InlineData(nameof(RunLimits.MaxTokens), 0)]
    [InlineData(nameof(RunLimits.MaxCost), 0)]
    [InlineData(nameof(RunLimits.MaxActiveTime), 0)]
    [InlineData(nameof(RunLimits.MaxToolCallsPerStep), 0)]
    [InlineData(nameof(RunLimits.MaxParallelToolCalls), -3)]
    [InlineData(nameof(RunLimits.MaxDepth), 0)]
    [InlineData(nameof(RunLimits.MaxAgents), 0)]
    [InlineData(nameof(RunLimits.RepeatedCallLimit), 0)]
    [InlineData(nameof(RunLimits.MaxOutputRepairs), -1)]
    public void A_negative_or_zero_limit_is_invalid(string limit, int value)
    {
        var limits = limit switch
        {
            nameof(RunLimits.MaxSteps) => RunLimits.Default with { MaxSteps = value },
            nameof(RunLimits.MaxTokens) => RunLimits.Default with { MaxTokens = value },
            nameof(RunLimits.MaxCost) => RunLimits.Default with { MaxCost = value },
            nameof(RunLimits.MaxActiveTime) => RunLimits.Default with { MaxActiveTime = TimeSpan.FromSeconds(value) },
            nameof(RunLimits.MaxToolCallsPerStep) => RunLimits.Default with { MaxToolCallsPerStep = value },
            nameof(RunLimits.MaxParallelToolCalls) => RunLimits.Default with { MaxParallelToolCalls = value },
            nameof(RunLimits.MaxDepth) => RunLimits.Default with { MaxDepth = value },
            nameof(RunLimits.MaxAgents) => RunLimits.Default with { MaxAgents = value },
            nameof(RunLimits.RepeatedCallLimit) => RunLimits.Default with { RepeatedCallLimit = value },
            _ => RunLimits.Default with { MaxOutputRepairs = value },
        };
        var errors = RunLimitsRules.Check(limits, null, "Limits").ToList();
        errors.Should().ContainSingle().Which.Should().Match<ConfigurationError>(e => e.Code == AgentErrorCodes.LimitsInvalid && e.Setting == $"Limits:{limit}");
        var build = () => Agents.Support().WithLimits(_ => limits).Build();
        build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().Contain(e => e.Code == AgentErrorCodes.LimitsInvalid);
    }

    [Fact]
    public void The_largest_time_is_not_finite()
    {
        RunLimitsRules.Check(RunLimits.Default with { MaxActiveTime = TimeSpan.MaxValue }, null, "Limits").Should().ContainSingle();
    }
}
