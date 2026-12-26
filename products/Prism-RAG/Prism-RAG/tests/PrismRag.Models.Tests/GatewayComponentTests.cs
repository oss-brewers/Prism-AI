using PrismRag.Abstractions.Models;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Security;
using PrismRag.Models.Gateway;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;

namespace PrismRag.Models.Tests;

/// <summary>Keeps the gateway's spans that belong to one trace, which the test starts, so that other tests' spans are left out.</summary>
internal sealed class TraceCapture : IDisposable
{
    private static readonly ActivitySource _tests = new("PrismRag.Tests.Gateway");
    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly Activity _root;

    public TraceCapture()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is ChatClientPipelineBuilder.ActivitySourceName or "PrismRag.Tests.Gateway",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == ChatClientPipelineBuilder.ActivitySourceName && activity.TraceId == _root!.TraceId)
                {
                    _spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
        _root = _tests.StartActivity("test")!;
    }

    public IReadOnlyList<Activity> Spans => [.. _spans];

    /// <summary>Every value the spans hold, in their tags and their events' tags.</summary>
    public string Everything => string.Join('\n', _spans.SelectMany(span => span.TagObjects.Select(tag => $"{tag.Key}={tag.Value}")
        .Concat(span.Events.SelectMany(item => item.Tags.Select(tag => $"{item.Name}:{tag.Key}={tag.Value}")))));

    public void Dispose()
    {
        _root.Dispose();
        _listener.Dispose();
    }
}

[Trait("Category", "Component")]
public sealed class TelemetryShapeTests
{
    private readonly FakeTimeProvider _time = new();

    private async Task<TraceCapture> CallAsync(bool capture, IRedactor? redactor = null)
    {
        var trace = new TraceCapture();
        using var provider = new ScriptedChatClient(_time) { ModelId = "scripted-chat" }.Reply("The answer is four.");
        using var pipeline = GatewayKit.ChatBuilder(_time, redactor).Build(provider, GatewayKit.Spec(capture: capture), tools: false);

        await pipeline.GetResponseAsync("What is two plus two, Ada Lovelace?", new ChatOptions { ModelId = "scripted-chat" }, GatewayKit.Cancellation);
        return trace;
    }

    [Fact]
    public async Task A_call__makes_one_span_with_the_generative_ai_attributes()
    {
        using var trace = await CallAsync(capture: false);

        var span = trace.Spans.Should().ContainSingle().Subject;
        span.GetTagItem("gen_ai.operation.name").Should().Be("chat");
        span.GetTagItem("gen_ai.request.model").Should().Be("scripted-chat");
        span.GetTagItem("gen_ai.usage.input_tokens").Should().NotBeNull();
        span.GetTagItem("gen_ai.usage.output_tokens").Should().Be(4);
    }

    [Fact]
    public async Task Content__is_absent_by_default()
    {
        using var trace = await CallAsync(capture: false);

        trace.Everything.Should().NotContain("Ada Lovelace").And.NotContain("The answer is four");
    }

    [Fact]
    public async Task Content__is_present_when_both_switches_are_on__as_it_was_sent_after_redaction()
    {
        using var trace = await CallAsync(capture: true, new NameRedactor());

        trace.Everything.Should().Contain("[name]").And.NotContain("Ada Lovelace");
        trace.Everything.Should().Contain("The answer is four");
    }

    private sealed class NameRedactor : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text.Replace("Ada Lovelace", "[name]", StringComparison.Ordinal);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class GatewayThroughResolverTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_call_through_the_resolver__writes_one_usage_record_and_one_span_per_call__and_keeps_to_its_limits()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["requestsPerMinute"] = "1" });
        var reference = Resolution.Reference(instance, ScriptedModelProvider.ChatModel);
        var use = new ModelUse("tests.gateway", $"assistant-{IdFactory.System.NewGuid():N}");
        using var trace = new TraceCapture();

        var (answer, refused) = await Resolution.InAsync(fixture, WorkspaceId.Parse(fixture.Team), async resolver =>
        {
            using var client = await resolver.GetChatClientAsync(reference, use, Cancellation);
            client.GetService<ScriptedChatClient>()!.Reply("Within the limit.").Reply("Beyond it.");
            var response = await client.GetResponseAsync("First?", cancellationToken: Cancellation);
            var second = () => client.GetResponseAsync("Second?", cancellationToken: Cancellation);
            return (response.Text, (await second.Should().ThrowAsync<ThrottledPortException>()).Which);
        });

        answer.Should().Be("Within the limit.");
        refused.RetryAfter.Should().BeGreaterThan(TimeSpan.FromSeconds(50), "the instance allows one request a minute, and an interactive use does not wait that long");
        await Eventually.BecomesTrueAsync(() => Task.FromResult(fixture.Usage.Records.Count(record => record.Resource == use.ResourceId) == 2), "both calls are metered", cancellationToken: Cancellation);
        var records = fixture.Usage.Records.Where(record => record.Resource == use.ResourceId).ToList();
        var metered = records.Should().ContainSingle(record => record.Outcome == UsageOutcome.Succeeded).Subject;
        metered.Source.Should().Be("tests.gateway");
        metered.Model.Should().Be(ScriptedModelProvider.ChatModel);
        metered.Provider.Should().Be(ScriptedModelProvider.ProviderId);
        metered.Workspace.Should().Be(WorkspaceId.Parse(fixture.Team));
        metered.OutputTokens.Should().BeGreaterThan(0);
        records.Should().ContainSingle(record => record.Outcome == UsageOutcome.Failed, "the refused call is metered as failed, with no tokens");
        trace.Spans.Should().HaveCount(2, "each call has its span");
        trace.Spans[0].GetTagItem("gen_ai.operation.name").Should().Be("chat");
        trace.Spans[0].Status.Should().NotBe(ActivityStatusCode.Error);
        trace.Spans[1].Status.Should().Be(ActivityStatusCode.Error, "the span of the refused call says it failed");
    }

    [Fact]
    public async Task An_embedding_call_through_the_resolver__is_batched_and_metered()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var use = new ModelUse("tests.embed", $"dataset-{IdFactory.System.NewGuid():N}") { Lane = ModelLane.Background };

        var vectors = await Resolution.InAsync(fixture, WorkspaceId.Parse(fixture.Team), async resolver =>
        {
            using var generator = await resolver.GetEmbeddingGeneratorAsync(Resolution.Reference(instance, ScriptedModelProvider.EmbeddingModel), use, Cancellation);
            return await generator.GenerateAsync([.. Enumerable.Range(0, 300).Select(index => $"passage {index}")], cancellationToken: Cancellation);
        });

        vectors.Should().HaveCount(300, "three batches of the default 128 inputs come back in order");
        await Eventually.BecomesTrueAsync(() => Task.FromResult(fixture.Usage.Records.Any(record => record.Resource == use.ResourceId)), "the call is metered", cancellationToken: Cancellation);
        fixture.Usage.Records.Should().ContainSingle(record => record.Resource == use.ResourceId).Which.Kind.Should().Be(UsageKind.Embedding);
    }
}
