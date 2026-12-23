using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Models;
using Prism.Gateway;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: <see cref="ModelParameters"/> written onto <see cref="ChatOptions"/> (design 05, section 4; MDL-7), and a parameter that a
/// model does not support follows its descriptor.</summary>
[Trait("Category", "Unit")]
public sealed class ModelParameterTests
{
    private static readonly ModelDescriptor Reasoner = Descriptor("reasoner", ModelCapabilities.Tools | ModelCapabilities.Reasoning | ModelCapabilities.PromptCaching);
    private static readonly ModelDescriptor Plain = Descriptor("plain", ModelCapabilities.Tools);

    [Fact]
    public void Every_parameter_maps_to_its_ChatOptions_member()
    {
        var parameters = new ModelParameters
        {
            Temperature = 0.2f,
            TopP = 0.9f,
            MaxOutputTokens = 800,
            StopSequences = ["END", "STOP"],
            Seed = 42,
            ReasoningEffort = "high",
        };

        var (options, warnings) = ModelParameterMapper.Map(parameters, null, [Reasoner]);

        (options.Temperature, options.TopP, options.MaxOutputTokens, options.Seed).Should().Be((0.2f, 0.9f, 800, 42L));
        options.StopSequences.Should().Equal("END", "STOP");
        options.Reasoning!.Effort.Should().Be(ReasoningEffort.High);
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void An_unset_parameter_leaves_the_option_and_the_given_options_are_not_changed()
    {
        var given = new ChatOptions { Temperature = 0.7f, MaxOutputTokens = 100, Reasoning = new ReasoningOptions { Output = ReasoningOutput.Summary } };

        var (options, _) = ModelParameterMapper.Map(new ModelParameters { MaxOutputTokens = 300, ReasoningEffort = "Low" }, given, [Reasoner]);

        (options.Temperature, options.MaxOutputTokens).Should().Be((0.7f, 300));
        options.Reasoning.Should().BeEquivalentTo(new ReasoningOptions { Effort = ReasoningEffort.Low, Output = ReasoningOutput.Summary });
        options.Should().NotBeSameAs(given);
        (given.MaxOutputTokens, given.Reasoning.Effort).Should().Be((100, null));
        ModelParameterMapper.Map(new ModelParameters(), null, []).Options.Should().BeEquivalentTo(new ChatOptions());
    }

    [Fact]
    public void Additional_is_passed_through_by_name()
    {
        var parameters = new ModelParameters
        {
            Additional = new Dictionary<string, JsonElement> { ["anthropic.thinking_budget"] = JsonElement.Parse("2048"), ["service_tier"] = JsonElement.Parse("\"flex\"") },
        };

        var (options, _) = ModelParameterMapper.Map(parameters, new ChatOptions { AdditionalProperties = new() { ["kept"] = 1 } }, [Plain]);

        options.AdditionalProperties!.Keys.Should().BeEquivalentTo("kept", "anthropic.thinking_budget", "service_tier");
        ((JsonElement)options.AdditionalProperties["anthropic.thinking_budget"]!).GetInt32().Should().Be(2048);
        ((JsonElement)options.AdditionalProperties["service_tier"]!).GetString().Should().Be("flex");
    }

    [Fact]
    public void An_unsupported_parameter_follows_the_descriptor()
    {
        var parameters = new ModelParameters
        {
            ReasoningEffort = "medium",
            Additional = new Dictionary<string, JsonElement> { [GatewayKeys.PromptCacheHint] = JsonElement.Parse("true") },
        };

        // Every model of the route declares reasoning and caching: both are written.
        var (supported, none) = ModelParameterMapper.Map(parameters, null, [Reasoner]);
        supported.Reasoning!.Effort.Should().Be(ReasoningEffort.Medium);
        supported.AdditionalProperties.Should().ContainKey(GatewayKeys.PromptCacheHint);
        none.Should().BeEmpty();

        // A fallback without them: each is dropped with a warning that names the model, and nothing else changes.
        var (dropped, warnings) = ModelParameterMapper.Map(parameters with { Temperature = 0.1f }, null, [Reasoner, Plain]);
        dropped.Reasoning.Should().BeNull();
        dropped.AdditionalProperties.Should().BeNull();
        dropped.Temperature.Should().Be(0.1f);
        warnings.Should().HaveCount(2).And.AllSatisfy(w => w.Should().Contain("scripted/plain"));

        // An effort that names no effort cannot be written, and is refused.
        foreach (var name in new[] { "extreme", "1", "", " high" })
        {
            var map = () => ModelParameterMapper.Map(new ModelParameters { ReasoningEffort = name }, null, [Reasoner]);
            map.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid, name);
        }
    }

    [Fact]
    public void An_effort_that_names_no_effort_is_refused_when_the_agent_is_built()
    {
        var build = () => Definition.Agents.Support().WithParameters(p => p with { ReasoningEffort = "maximal" }).Build();

        var error = build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ConfigurationInvalid, "Parameters.ReasoningEffort"));
        Definition.Agents.Support().WithParameters(p => p with { ReasoningEffort = "ExtraHigh" }).Build().Parameters.ReasoningEffort.Should().Be("ExtraHigh");
    }

    private static ModelDescriptor Descriptor(string name, ModelCapabilities capabilities) =>
        new(new ModelRef("scripted", name), ModelKind.Chat, capabilities, 128_000, 4096, null, null);
}
