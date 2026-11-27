using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Security;
using PrismRag.Models.Contracts;
using PrismRag.Models.Gateway;
using PrismRag.Platform.Contracts;
using PrismRag.Plugins.Sdk;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Models.Tests;

/// <summary>What the gateway tests share: a call's context, the usage queue, the pipeline builders.</summary>
internal static class GatewayKit
{
    public static readonly WorkspaceId Workspace = WorkspaceId.New(IdFactory.System);

    public static readonly UserId User = UserId.New(IdFactory.System);

    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static ModelCallContext Context(ModelUse? use = null, Guid? instance = null) =>
        new(Workspace, User, new ModelRef("m", "main", "acme"), instance ?? IdFactory.System.NewGuid(), new ModelDescriptor("m", ModelCapabilities.Chat | ModelCapabilities.Embedding, MaxOutputTokens: 100), use ?? new ModelUse("chat", "assistant-1"));

    public static IOptions<GatewayOptions> Options(GatewayOptions? options = null) => Microsoft.Extensions.Options.Options.Create(options ?? new GatewayOptions());

    public static UsageChannel Channel(int capacity = 1000) => new(Options(new GatewayOptions { UsageCapacity = capacity }));

    public static List<UsageRecord> Drain(UsageChannel channel)
    {
        var records = new List<UsageRecord>();
        while (channel.Reader.TryRead(out var record))
        {
            records.Add(record);
        }

        return records;
    }

    public static ChatClientPipelineBuilder ChatBuilder(TimeProvider time, IRedactor? redactor = null, GatewayOptions? options = null) =>
        new(redactor is null ? [] : [redactor], new RateLimiterRegistry(time), Options(options), NullLoggerFactory.Instance, time);

    public static PipelineSpec Spec(Dictionary<string, string>? settings = null, ModelLane lane = ModelLane.Interactive, bool capture = false, ModelDescriptor? model = null) =>
        new(Workspace, IdFactory.System.NewGuid(), settings ?? [], model ?? new ModelDescriptor("m", ModelCapabilities.Chat, MaxOutputTokens: 100), lane, capture);
}

[Trait("Category", "Unit")]
public sealed class UsageMeteringChatClientTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public async Task A_call__records_the_usage_the_provider_reports_with_its_time()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).Delay(TimeSpan.FromMilliseconds(250)).Reply("Twelve chars");
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(), channel, _time);

        var answering = client.GetResponseAsync("What is the answer to this?", cancellationToken: GatewayKit.Cancellation);
        _time.Advance(TimeSpan.FromMilliseconds(250));
        var response = await answering;

        var record = GatewayKit.Drain(channel).Should().ContainSingle().Subject;
        record.Kind.Should().Be(UsageKind.Chat);
        record.InputTokens.Should().Be(response.Usage!.InputTokenCount);
        record.OutputTokens.Should().Be(3);
        record.Duration.Should().Be(TimeSpan.FromMilliseconds(250));
        record.Outcome.Should().Be(UsageOutcome.Succeeded);
    }

    [Fact]
    public async Task A_stream__records_the_usage_of_its_final_update()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).ReplyStreaming("Hello, ", "streamed ", "world");
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(), channel, _time);

        var text = string.Concat(await client.GetStreamingResponseAsync("Hi", cancellationToken: GatewayKit.Cancellation).Select(update => update.Text).ToListAsync(GatewayKit.Cancellation));

        text.Should().Be("Hello, streamed world");
        var record = GatewayKit.Drain(channel).Should().ContainSingle().Subject;
        record.OutputTokens.Should().Be("Hello, streamed world".Length / 4);
        record.Outcome.Should().Be(UsageOutcome.Succeeded);
    }

    [Fact]
    public async Task A_failure__is_recorded_with_its_outcome_and_no_tokens()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).Throw(new TransientPortException("down"));
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(), channel, _time);

        var calling = () => client.GetResponseAsync("Hi", cancellationToken: GatewayKit.Cancellation);

        await calling.Should().ThrowAsync<TransientPortException>();
        var record = GatewayKit.Drain(channel).Should().ContainSingle().Subject;
        record.Outcome.Should().Be(UsageOutcome.Failed);
        record.InputTokens.Should().Be(0);
        record.OutputTokens.Should().Be(0);
    }

    [Fact]
    public async Task A_stream_that_fails__is_recorded_as_failed()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).Throw(new TransientPortException("down"));
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(), channel, _time);

        var reading = async () => await client.GetStreamingResponseAsync("Hi", cancellationToken: GatewayKit.Cancellation).ToListAsync(GatewayKit.Cancellation);

        await reading.Should().ThrowAsync<TransientPortException>();
        GatewayKit.Drain(channel).Should().ContainSingle().Which.Outcome.Should().Be(UsageOutcome.Failed);
    }

    [Fact]
    public async Task A_cancelled_call_or_stream__is_recorded_as_cancelled()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).Reply("never").ReplyStreaming("never");
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(), channel, _time);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var calling = () => client.GetResponseAsync("Hi", cancellationToken: cancelled.Token);
        var reading = async () => await client.GetStreamingResponseAsync("Hi", cancellationToken: cancelled.Token).ToListAsync(cancelled.Token);

        await calling.Should().ThrowAsync<OperationCanceledException>();
        await reading.Should().ThrowAsync<OperationCanceledException>();
        GatewayKit.Drain(channel).Should().HaveCount(2).And.OnlyContain(record => record.Outcome == UsageOutcome.Cancelled);
    }

    [Fact]
    public async Task A_record__is_tagged_with_the_workspace_user_feature_resource_and_model()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new ScriptedChatClient(_time).Reply("ok");
        using var client = new UsageMeteringChatClient(provider, GatewayKit.Context(new ModelUse("enrichment.keywords", "dataset-7")), channel, _time);

        await client.GetResponseAsync("Hi", cancellationToken: GatewayKit.Cancellation);

        var record = GatewayKit.Drain(channel).Single();
        record.Workspace.Should().Be(GatewayKit.Workspace);
        record.User.Should().Be(GatewayKit.User);
        record.Source.Should().Be("enrichment.keywords");
        record.Resource.Should().Be("dataset-7");
        record.Provider.Should().Be("acme");
        record.Model.Should().Be("m");
    }

    [Fact]
    public async Task An_embedding_call__is_metered_too()
    {
        using var channel = GatewayKit.Channel();
        using var provider = new HashEmbeddingGenerator(8);
        using var generator = new UsageMeteringEmbeddingGenerator(provider, GatewayKit.Context(), channel, _time);
        using var failing = new UsageMeteringEmbeddingGenerator(new FailingGenerator(), GatewayKit.Context(), channel, _time);

        await generator.GenerateAsync(["a", "b"], cancellationToken: GatewayKit.Cancellation);
        var calling = () => failing.GenerateAsync(["a"], cancellationToken: GatewayKit.Cancellation);
        await calling.Should().ThrowAsync<TransientPortException>();

        var records = GatewayKit.Drain(channel);
        records.Should().HaveCount(2).And.OnlyContain(record => record.Kind == UsageKind.Embedding);
        records.Select(record => record.Outcome).Should().Equal(UsageOutcome.Succeeded, UsageOutcome.Failed);
    }

    private sealed class FailingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new TransientPortException("down");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

[Trait("Category", "Unit")]
public sealed class RateLimitingChatClientTests
{
    private readonly FakeTimeProvider _time = new();

    private static ModelDescriptor Model => new("m", ModelCapabilities.Chat, MaxOutputTokens: 10);

    private InstanceBudget Budget(int? requests = null, int? tokens = null) => new(new InstanceRateLimits(requests, tokens), _time);

    [Fact]
    public async Task A_call_within_the_budget__passes_at_once()
    {
        using var provider = new ScriptedChatClient(_time).Reply("one").Reply("two");
        using var client = new RateLimitingChatClient(provider, Budget(requests: 2), Model, ModelLane.Interactive, TimeSpan.Zero, _time);

        (await client.GetResponseAsync("a", cancellationToken: GatewayKit.Cancellation)).Text.Should().Be("one");
        (await client.GetResponseAsync("b", cancellationToken: GatewayKit.Cancellation)).Text.Should().Be("two");
    }

    [Fact]
    public async Task Beyond_the_request_rate__a_background_call_waits_its_turn()
    {
        using var provider = new ScriptedChatClient(_time).Reply("one").Reply("two");
        var budget = Budget(requests: 1);
        using var limited = new RateLimitingChatClient(provider, budget, Model, ModelLane.Background, TimeSpan.Zero, _time);

        await limited.GetResponseAsync("a", cancellationToken: GatewayKit.Cancellation);
        var second = limited.GetResponseAsync("b", cancellationToken: GatewayKit.Cancellation);
        await Task.Yield();
        second.IsCompleted.Should().BeFalse("the minute's one request is spent");
        _time.Advance(TimeSpan.FromSeconds(30));
        second.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromSeconds(30));

        (await second).Text.Should().Be("two");
    }

    [Fact]
    public async Task Beyond_the_request_rate__an_interactive_call_fails_fast_with_a_time_to_try_again()
    {
        using var provider = new ScriptedChatClient(_time).Reply("one");
        using var client = new RateLimitingChatClient(provider, Budget(requests: 1), Model, ModelLane.Interactive, TimeSpan.FromSeconds(2), _time);
        await client.GetResponseAsync("a", cancellationToken: GatewayKit.Cancellation);

        var calling = () => client.GetResponseAsync("b", cancellationToken: GatewayKit.Cancellation);

        var refused = (await calling.Should().ThrowAsync<ThrottledPortException>()).Which;
        refused.RetryAfter.Should().BeCloseTo(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1));
        provider.Requests.Should().ContainSingle("the refused call never reached the provider");
    }

    [Fact]
    public async Task An_interactive_call__waits_out_a_short_shortfall()
    {
        using var provider = new ScriptedChatClient(_time).Reply("two");
        var budget = Budget(requests: 60);
        for (var spent = 0; spent < 60; spent++)
        {
            budget.TryAcquire(0).Should().Be(TimeSpan.Zero);
        }

        using var client = new RateLimitingChatClient(provider, budget, Model, ModelLane.Interactive, TimeSpan.FromSeconds(2), _time);
        var call = client.GetResponseAsync("b", cancellationToken: GatewayKit.Cancellation);
        call.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromSeconds(1));

        (await call).Text.Should().Be("two", "one second refills one request, within the interactive wait");
    }

    [Fact]
    public async Task A_reservation__is_settled_with_the_tokens_used_downward_and_upward()
    {
        var budget = Budget(tokens: 1000);
        using var small = new ScriptedChatClient(_time).Reply("ok");
        using var client = new RateLimitingChatClient(small, budget, Model, ModelLane.Interactive, TimeSpan.Zero, _time);

        await client.GetResponseAsync("Four", cancellationToken: GatewayKit.Cancellation);
        var afterSmall = budget.TokensAvailable;
        using var large = new UsageReportingClient(500);
        using var big = new RateLimitingChatClient(large, budget, Model, ModelLane.Interactive, TimeSpan.Zero, _time);
        await big.GetResponseAsync("Four", cancellationToken: GatewayKit.Cancellation);

        afterSmall.Should().Be(1000 - 2, "the reservation of the prompt and ten output tokens was cut to the two tokens used");
        budget.TokensAvailable.Should().Be(1000 - 2 - 500, "a call that used more than it reserved pays the rest");
    }

    [Fact]
    public async Task A_stream__settles_its_reservation_with_its_reported_usage()
    {
        var budget = Budget(tokens: 1000);
        using var provider = new ScriptedChatClient(_time).ReplyStreaming("abcd", "efgh");
        using var client = new RateLimitingChatClient(provider, budget, Model, ModelLane.Interactive, TimeSpan.Zero, _time);

        await client.GetStreamingResponseAsync("Four", cancellationToken: GatewayKit.Cancellation).ToListAsync(GatewayKit.Cancellation);

        budget.TokensAvailable.Should().Be(1000 - 3, "one input token and two output tokens");
    }

    [Fact]
    public void Two_instances__have_their_own_budgets()
    {
        var registry = new RateLimiterRegistry(_time);
        var limits = new InstanceRateLimits(1, null);
        var first = registry.For(IdFactory.System.NewGuid(), limits)!;
        var second = registry.For(IdFactory.System.NewGuid(), limits)!;
        var same = registry.For(Guid.Empty, limits);

        first.TryAcquire(0).Should().Be(TimeSpan.Zero);
        first.TryAcquire(0).Should().BeGreaterThan(TimeSpan.Zero);
        second.TryAcquire(0).Should().Be(TimeSpan.Zero, "the other instance's budget is untouched");
        registry.For(Guid.Empty, limits).Should().BeSameAs(same);
        registry.For(Guid.Empty, new InstanceRateLimits(null, null)).Should().BeNull("no limit applies");
    }

    [Fact]
    public void Limits__come_from_the_settings_before_the_models_metadata()
    {
        var model = new ModelDescriptor("m", ModelCapabilities.Chat, Extra: new Dictionary<string, string> { ["requestsPerMinute"] = "30", ["tokensPerMinute"] = "9000" });

        InstanceRateLimits.From(new Dictionary<string, string> { ["requestsPerMinute"] = "5" }, model).Should().Be(new InstanceRateLimits(5, 9000));
        InstanceRateLimits.From(new Dictionary<string, string> { ["requestsPerMinute"] = "none" }, new ModelDescriptor("m", ModelCapabilities.Chat)).Any.Should().BeFalse();
    }

    [Fact]
    public async Task An_embedding_call__waits_for_its_tokens()
    {
        var budget = Budget(tokens: 6);
        using var provider = new HashEmbeddingGenerator(4);
        using var generator = new RateLimitingEmbeddingGenerator(provider, budget, ModelLane.Interactive, TimeSpan.Zero, _time);

        await generator.GenerateAsync(["abcdefghijkl"], cancellationToken: GatewayKit.Cancellation);
        budget.TokensAvailable.Should().Be(5, "four tokens were reserved, and the provider reported one");
        var calling = () => generator.GenerateAsync(["abcdefghijklmnopqr"], cancellationToken: GatewayKit.Cancellation);

        await calling.Should().ThrowAsync<ThrottledPortException>("six estimated tokens are more than the five left");
    }

    private sealed class UsageReportingClient(long total) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "long")) { Usage = new UsageDetails { TotalTokenCount = total } });

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ChatClientPipelineOrderTests
{
    private readonly FakeTimeProvider _time = new();

    private static Func<string, IChatClient, IChatClient> Probe(List<string> entered) => (stage, client) => new ProbeClient(stage, client, entered);

    [Fact]
    public async Task The_decorators__are_entered_in_the_documented_order()
    {
        var entered = new List<string>();
        using var provider = new ScriptedChatClient(_time).Reply("ok");
        using var pipeline = GatewayKit.ChatBuilder(_time, new UpperCaseRedactor()).Build(provider, GatewayKit.Spec(new() { ["requestsPerMinute"] = "60" }), tools: false, Probe(entered));

        await pipeline.GetResponseAsync("hello", cancellationToken: GatewayKit.Cancellation);

        entered.Should().Equal("redaction", "telemetry", "rate-limiting", "provider");
        provider.Requests.Single().LastUserText.Should().Be("HELLO", "the redactor ran before the provider");
    }

    [Fact]
    public async Task Tools__bring_the_tool_loop_with_its_iteration_cap()
    {
        var entered = new List<string>();
        using var provider = new ScriptedChatClient(_time).CallTool("lookup").CallTool("lookup").CallTool("lookup").Reply("done");
        var calls = 0;
        var tool = AIFunctionFactory.Create(() => ++calls, "lookup");
        using var pipeline = GatewayKit.ChatBuilder(_time, options: new GatewayOptions { MaxToolIterations = 2 }).Build(provider, GatewayKit.Spec(), tools: true, Probe(entered));

        await pipeline.GetResponseAsync("go", new ChatOptions { Tools = [tool] }, GatewayKit.Cancellation);

        entered.Distinct().Should().Equal("telemetry", "function-invocation", "provider");
        calls.Should().BeInRange(1, 2, "the loop stops at its cap of two round trips");
        provider.RemainingTurns.Should().BeGreaterThan(0, "the scripted calls beyond the cap were never asked for");
    }

    [Fact]
    public async Task No_tools__leave_the_tool_loop_out__and_no_limits_leave_rate_limiting_out()
    {
        var entered = new List<string>();
        using var provider = new ScriptedChatClient(_time).Reply("ok");
        using var pipeline = GatewayKit.ChatBuilder(_time).Build(provider, GatewayKit.Spec(), tools: false, Probe(entered));

        await pipeline.GetResponseAsync("go", cancellationToken: GatewayKit.Cancellation);

        entered.Should().Equal("telemetry", "provider");
    }

    [Fact]
    public async Task The_selector__chooses_the_pipeline_by_the_calls_tools__and_disposing_it_closes_nothing()
    {
        using var provider = new ScriptedChatClient(_time).Reply("plain").Reply("with tools");
        var pipelines = new ChatPipelines(provider, GatewayKit.ChatBuilder(_time), GatewayKit.Spec());
        var selector = new ChatPipelineSelector(pipelines, ModelLane.Interactive, capture: false);

        var plain = await selector.GetResponseAsync("a", cancellationToken: GatewayKit.Cancellation);
        var withTools = await selector.GetResponseAsync("b", new ChatOptions { Tools = [AIFunctionFactory.Create(() => 1, "one")] }, GatewayKit.Cancellation);
        selector.Dispose();

        plain.Text.Should().Be("plain");
        withTools.Text.Should().Be("with tools");
        selector.GetService(typeof(ChatPipelineSelector)).Should().BeSameAs(selector);
        selector.GetService(typeof(ScriptedChatClient)).Should().BeSameAs(provider);
        pipelines.For(ModelLane.Interactive, tools: false, capture: false).Should().BeSameAs(pipelines.For(ModelLane.Interactive, tools: false, capture: false));
        pipelines.Dispose();
    }

    private sealed class ProbeClient(string stage, IChatClient inner, List<string> entered) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            entered.Add(stage);
            return base.GetResponseAsync(messages, options, cancellationToken);
        }
    }

    private sealed class UpperCaseRedactor : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text.ToUpperInvariant();
    }
}

[Trait("Category", "Unit")]
public sealed class BatchingEmbeddingGeneratorTests
{
    private static BatchingEmbeddingGenerator Batching(IEmbeddingGenerator<string, Embedding<float>> inner, int maxInputs = 100, int maxTokens = 1000, int concurrency = 4) =>
        new(inner, new EmbeddingBatchLimits(maxInputs, maxTokens), concurrency);

    [Fact]
    public void Inputs__are_split_by_the_most_inputs_a_request_takes()
    {
        using var batching = Batching(new HashEmbeddingGenerator(4), maxInputs: 2);

        batching.Split(["a", "b", "c", "d", "e"]).Should().Equal((0, 2, false), (2, 2, false), (4, 1, false));
    }

    [Fact]
    public void Inputs__are_split_by_the_tokens_a_request_takes()
    {
        using var batching = Batching(new HashEmbeddingGenerator(4), maxTokens: 4);

        // Each input of six characters is estimated at two tokens.
        batching.Split(["abcdef", "abcdef", "abcdef"]).Should().Equal((0, 2, false), (2, 1, false));
    }

    [Fact]
    public async Task The_embeddings__come_back_in_the_order_of_the_inputs()
    {
        using var inner = new RecordingGenerator(TimeSpan.Zero);
        using var batching = Batching(inner, maxInputs: 2);
        string[] inputs = ["one", "two", "three", "four", "five"];

        var embeddings = await batching.GenerateAsync(inputs, cancellationToken: GatewayKit.Cancellation);

        embeddings.Select(embedding => (int)embedding.Vector.Span[0]).Should().Equal(3, 3, 5, 4, 4);
        inner.Calls.Should().Be(3);
        embeddings.Usage!.InputTokenCount.Should().Be(5, "the batches' usage is added up");
    }

    [Fact]
    public async Task An_input_too_long_for_a_request__is_sent_alone_and_flagged()
    {
        using var inner = new RecordingGenerator(TimeSpan.Zero);
        using var batching = Batching(inner, maxTokens: 3);

        var embeddings = await batching.GenerateAsync(["ab", new string('x', 30), "cd"], cancellationToken: GatewayKit.Cancellation);

        batching.Split(["ab", new string('x', 30), "cd"]).Should().Equal((0, 1, false), (1, 1, true), (2, 1, false));
        embeddings[1].AdditionalProperties![BatchingEmbeddingGenerator.OversizeProperty].Should().Be(true);
        embeddings[0].AdditionalProperties.Should().BeNull();
    }

    [Fact]
    public async Task Batches__run_no_more_than_the_concurrency_at_once()
    {
        using var inner = new RecordingGenerator(TimeSpan.FromMilliseconds(30));
        using var batching = Batching(inner, maxInputs: 1, concurrency: 2);

        await batching.GenerateAsync([.. Enumerable.Range(0, 8).Select(index => $"input {index}")], cancellationToken: GatewayKit.Cancellation);

        inner.MostAtOnce.Should().Be(2);
    }

    [Fact]
    public async Task No_inputs__ask_the_provider_nothing()
    {
        using var inner = new RecordingGenerator(TimeSpan.Zero);
        using var batching = Batching(inner);

        (await batching.GenerateAsync([], cancellationToken: GatewayKit.Cancellation)).Should().BeEmpty();
        inner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task A_provider_that_returns_too_few_embeddings__fails_the_call()
    {
        using var batching = Batching(new ShortGenerator());

        var calling = () => batching.GenerateAsync(["a", "b"], cancellationToken: GatewayKit.Cancellation);

        await calling.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void The_limits__come_from_the_models_metadata_or_the_defaults()
    {
        EmbeddingBatchLimits.Of(new ModelDescriptor("e", ModelCapabilities.Embedding, Extra: new Dictionary<string, string> { ["maxInputsPerRequest"] = "16", ["maxTokensPerRequest"] = "8000" }))
            .Should().Be(new EmbeddingBatchLimits(16, 8000));
        EmbeddingBatchLimits.Of(new ModelDescriptor("e", ModelCapabilities.Embedding)).Should().Be(EmbeddingBatchLimits.Default);
    }

    /// <summary>Embeds each input as a vector holding its length, reports a token per input, and records how many calls overlap.</summary>
    private sealed class RecordingGenerator(TimeSpan delay) : IEmbeddingGenerator<string, Embedding<float>>
    {
        private int _running;
        private int _most;
        private int _calls;

        public int Calls => _calls;

        public int MostAtOnce => _most;

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            var running = Interlocked.Increment(ref _running);
            InterlockedMax(ref _most, running);
            try
            {
                await Task.Delay(delay, cancellationToken);
                var list = values.ToList();
                return new GeneratedEmbeddings<Embedding<float>>(list.Select(value => new Embedding<float>(new float[] { value.Length })))
                {
                    Usage = new UsageDetails { InputTokenCount = list.Count },
                };
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }

    private sealed class ShortGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(new float[] { 1 })]));

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

[Trait("Category", "Unit")]
public sealed class UsageFlushServiceTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingUsageSink _sink = new();

    private static UsageRecord Record(int number) => new()
    {
        Workspace = GatewayKit.Workspace,
        Kind = UsageKind.Chat,
        Provider = "acme",
        OccurredAt = DateTimeOffset.UnixEpoch.AddSeconds(number),
        InputTokens = number,
    };

    private UsageFlushService Service(UsageChannel channel, int batchSize = 3) =>
        new(channel, _sink, GatewayKit.Options(new GatewayOptions { UsageBatchSize = batchSize, UsageFlushInterval = TimeSpan.FromSeconds(2), UsageSinkRetries = 2 }), _time, NullLogger<UsageFlushService>.Instance);

    [Fact]
    public async Task A_full_batch__is_written_at_once()
    {
        using var channel = GatewayKit.Channel();
        using var service = Service(channel);
        foreach (var number in Enumerable.Range(1, 3))
        {
            channel.Write(Record(number));
        }

        (await service.FlushNextAsync(GatewayKit.Cancellation)).Should().BeTrue();

        _sink.Batches.Should().ContainSingle().Which.Select(record => record.InputTokens).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task A_batch_that_does_not_fill__is_written_when_the_interval_is_over()
    {
        using var channel = GatewayKit.Channel();
        using var service = Service(channel);
        channel.Write(Record(1));

        var flushing = service.FlushNextAsync(GatewayKit.Cancellation);
        await Task.Delay(20, GatewayKit.Cancellation);
        flushing.IsCompleted.Should().BeFalse("the batch waits for more");
        channel.Write(Record(2));
        await AdvanceUntilAsync(() => flushing.IsCompleted);

        _sink.Records.Select(record => record.InputTokens).Should().Equal(1, 2);
    }

    [Fact]
    public async Task A_batch_the_sink_refuses__is_tried_again__and_dropped_after_the_last_try()
    {
        using var channel = GatewayKit.Channel();
        using var service = Service(channel, batchSize: 1);
        _sink.FailNext(1);
        channel.Write(Record(1));

        var flushing = service.FlushNextAsync(GatewayKit.Cancellation);
        await AdvanceUntilAsync(() => flushing.IsCompleted);
        _sink.Records.Should().ContainSingle("the second try succeeded");

        _sink.FailNext(3);
        channel.Write(Record(2));
        flushing = service.FlushNextAsync(GatewayKit.Cancellation);
        await AdvanceUntilAsync(() => flushing.IsCompleted);

        _sink.Attempts.Should().Be(5, "one try and two retries for the second batch");
        _sink.Records.Should().ContainSingle("the second batch was dropped");
    }

    [Fact]
    public async Task Under_sustained_backpressure__the_oldest_records_are_dropped_and_counted_and_callers_never_wait()
    {
        using var channel = GatewayKit.Channel(capacity: 2);
        var writing = Stopwatch.StartNew();
        foreach (var number in Enumerable.Range(1, 5))
        {
            channel.Write(Record(number));
        }

        writing.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        channel.Dropped.Should().Be(3);
        using var service = Service(channel, batchSize: 2);
        await service.FlushNextAsync(GatewayKit.Cancellation);
        _sink.Records.Select(record => record.InputTokens).Should().Equal(4, 5);
    }

    [Fact]
    public async Task The_service__writes_until_it_is_stopped()
    {
        using var channel = GatewayKit.Channel();
        using var service = Service(channel, batchSize: 1);
        await service.StartAsync(GatewayKit.Cancellation);
        channel.Write(Record(1));

        await Testing.Infrastructure.Eventually.BecomesTrueAsync(() => Task.FromResult(_sink.Records.Count == 1), "the running service writes the record", cancellationToken: GatewayKit.Cancellation);
        await service.StopAsync(GatewayKit.Cancellation);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        (await service.FlushNextAsync(stopped.Token)).Should().BeFalse();
    }

    // A timer may be set just after the time moves, so the time moves a second at a time until the work is done.
    private async Task AdvanceUntilAsync(Func<bool> done) =>
        await Testing.Infrastructure.Eventually.BecomesTrueAsync(
            () =>
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                return Task.FromResult(done());
            },
            "the work finishes as the time passes",
            cancellationToken: GatewayKit.Cancellation);
}

[Trait("Category", "Unit")]
public sealed class GatewayOptionsTests
{
    [Fact]
    public void Options_out_of_range__stop_the_host()
    {
        var result = new GatewayOptionsValidator().Validate(null, new GatewayOptions { MaxToolIterations = 0, UsageCapacity = 0, UsageBatchSize = 0, UsageFlushInterval = TimeSpan.Zero, UsageSinkRetries = -1, EmbeddingConcurrency = 0, InteractiveMaxWait = TimeSpan.FromSeconds(-1) });

        result.Failed.Should().BeTrue();
        result.Failures.Should().HaveCount(7);
        new GatewayOptionsValidator().Validate(null, new GatewayOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task Content__is_recorded_only_when_the_deployment_and_the_workspace_both_allow_it()
    {
        var settings = new MemorySettings();
        var off = new TelemetryContentPolicy(GatewayKit.Options(), settings);
        var on = new TelemetryContentPolicy(GatewayKit.Options(new GatewayOptions { CaptureContent = true }), settings);

        (await on.CaptureAsync(GatewayKit.Workspace, GatewayKit.Cancellation)).Should().BeFalse("the workspace has not opted in");
        await settings.SetAsync(TelemetryContentPolicy.WorkspaceOptIn, true, GatewayKit.Workspace, GatewayKit.Cancellation);
        (await on.CaptureAsync(GatewayKit.Workspace, GatewayKit.Cancellation)).Should().BeTrue();
        (await off.CaptureAsync(GatewayKit.Workspace, GatewayKit.Cancellation)).Should().BeFalse("the deployment does not allow it");
    }

    [Fact]
    public void A_token_estimate__is_a_token_for_every_three_characters()
    {
        TokenEstimate.Of((string?)null).Should().Be(0);
        TokenEstimate.Of("abcd").Should().Be(2);
        TokenEstimate.Of([new ChatMessage(ChatRole.User, "abc")]).Should().Be(5);
    }

    [Fact]
    public void With_the_models_counter__the_counter_counts()
    {
        var counter = PrismRag.Infrastructure.Text.FallbackTokenCounter.Instance;
        List<ChatMessage> messages = [new(ChatRole.User, "hello world")];

        TokenEstimate.Of("hello world", counter).Should().Be(counter.Count("hello world"));
        TokenEstimate.Of((string?)null, counter).Should().Be(0);
        TokenEstimate.Of(messages, counter).Should().Be(counter.Count(messages));
        TokenEstimate.Of("hello world", null).Should().Be(TokenEstimate.Of("hello world"));
    }

    private sealed class MemorySettings : ISettings
    {
        private readonly Dictionary<(string, WorkspaceId?), object?> _values = [];

        public Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) =>
            Task.FromResult(_values.TryGetValue((key.Name, workspace), out var value) ? (T)value! : key.Default);

        public Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken)
        {
            _values[(key.Name, workspace)] = value;
            return Task.FromResult(Result.Success());
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ReasoningNormalizerTests
{
    private static List<(string Kind, string Text)> Read(IEnumerable<AIContent> contents) =>
        [.. contents.Select(content => content switch
        {
            TextReasoningContent reasoning => ("reasoning", reasoning.Text),
            TextContent text => ("text", text.Text),
            _ => ("other", string.Empty),
        })];

    [Fact]
    public void Inline_tags__are_split_into_reasoning_and_text__across_chunk_boundaries()
    {
        var normalizer = new ReasoningNormalizer();
        var contents = new List<AIContent>();

        foreach (var chunk in new[] { "<thi", "nk>Weigh it", " up.</th", "ink>The answer", " is 4." })
        {
            contents.AddRange(normalizer.Push(chunk));
        }

        contents.AddRange(normalizer.Flush());
        var read = Read(contents);
        string.Concat(read.Where(part => part.Kind == "reasoning").Select(part => part.Text)).Should().Be("Weigh it up.");
        string.Concat(read.Where(part => part.Kind == "text").Select(part => part.Text)).Should().Be("The answer is 4.");
    }

    [Fact]
    public void Text_without_tags__is_unchanged()
    {
        Read(ReasoningNormalizer.Normalize("Plain <b>answer</b> with a < sign")).Should().Equal(("text", "Plain <b>answer</b> with a < sign"));
    }

    [Fact]
    public void An_unclosed_tag_at_the_end__leaves_its_text_as_reasoning()
    {
        Read(ReasoningNormalizer.Normalize("Before<think>still thinking")).Should().Equal(("text", "Before"), ("reasoning", "still thinking"));
        Read(ReasoningNormalizer.Normalize("<r>why</r>so", "<r>", "</r>")).Should().Equal(("reasoning", "why"), ("text", "so"));
        var empty = () => new ReasoningNormalizer(string.Empty);
        empty.Should().Throw<ArgumentException>();
    }
}

[Trait("Category", "Unit")]
public sealed class ModelErrorMappingTests
{
    [Fact]
    public void Each_port_failure__becomes_its_model_error_and_status()
    {
        var cases = new (PortException Failure, string Code, int Status)[]
        {
            (new ThrottledPortException("busy", TimeSpan.FromSeconds(3)), ModelsErrorCodes.RateLimited, 429),
            (new ThrottledPortException("busy"), ModelsErrorCodes.RateLimited, 429),
            (new TimeoutPortException("slow"), ModelsErrorCodes.Timeout, 504),
            (new TransientPortException("down"), ModelsErrorCodes.ProviderUnavailable, 503),
            (new AuthenticationPortException("no"), ModelsErrorCodes.AuthFailed, 503),
            (new PermanentPortException("bad"), ModelsErrorCodes.BadRequest, 422),
        };

        foreach (var (failure, code, status) in cases)
        {
            var error = ModelErrors.From(failure);
            error.Code.Should().Be(code);
            PrismRag.Infrastructure.Api.ProblemMapping.StatusCodeOf(error).Should().Be(status, $"{failure.GetType().Name} answers {status}");
        }

        ModelErrors.From(new ThrottledPortException("busy", TimeSpan.FromSeconds(3))).Message.Should().Contain("3 seconds");
    }
}
