using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Models;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: prompt caching (design 05, section 8; MDL-9). The definition's hint, <see cref="GatewayKeys.PromptCacheHint"/> among its
/// additional parameters, reaches the request; the gateway's provider package marks the prefix; the tokens read from and written to the
/// cache are reported apart.</summary>
[Trait("Category", "Component")]
public sealed class PromptCacheTests
{
    private const ModelCapabilities Caching = ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.PromptCaching;

    [Fact]
    public async Task The_caching_hint_of_the_definition_reaches_the_request()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("cached", capabilities: Caching).Enqueue(ScriptedSteps.Answer("ok")))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/cached")
                .WithParameters(p => p with { Additional = new Dictionary<string, JsonElement> { [GatewayKeys.PromptCacheHint] = JsonElement.Parse("true") } }))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var chain = Chain(host, context);
        var route = await new StepModelClientFactory(host.Gateway, host.Models.Catalogue).ResolveAsync(context, Ct);
        var (options, warnings) = ModelParameterMapper.Map(context.Parameters, null, route);

        await chain.Client.GetResponseAsync([Ask()], options, Ct);

        warnings.Should().BeEmpty();
        recording.Requests.Single().Requires.Should().HaveFlag(ModelCapabilities.PromptCaching);
        host.Model("cached").Requests.Single().Options!.AdditionalProperties.Should().ContainKey(GatewayKeys.PromptCacheHint);
    }

    [Fact]
    public async Task Cached_tokens_are_reported_apart()
    {
        var usage = new UsageDetails { InputTokenCount = 2_000, CachedInputTokenCount = 1_500, OutputTokenCount = 40, AdditionalCounts = new() { [GatewayKeys.CacheWriteTokens] = 500 } };
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("cached", capabilities: Caching).Enqueue(new ScriptedResponse { Text = "ok", Usage = usage }))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/cached"))
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();

        await Chain(host, context, journal).Client.GetResponseAsync([Ask()], cancellationToken: Ct);

        var recorded = journal.Records.Values.Single().Usage;
        (recorded.InputTokens, recorded.CachedTokens, recorded.CacheWriteTokens, recorded.OutputTokens).Should().Be((2_000L, 1_500L, 500L, 40L),
            "the cache counts are parts of the input count, reported apart");
    }
}
