using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;

namespace PrismRag.Conformance;

/// <summary>A message as the provider received it.</summary>
/// <param name="Role">Its role, as the provider names it: <c>system</c>, <c>user</c>, <c>assistant</c>, <c>tool</c>.</param>
/// <param name="Text">Its text.</param>
public sealed record WireMessage(string Role, string Text);

/// <summary>A chat request as the provider received it.</summary>
/// <param name="Messages">The messages, in order.</param>
/// <param name="Temperature">The temperature, when sent.</param>
/// <param name="TopP">The nucleus sampling value, when sent.</param>
/// <param name="MaxTokens">The most output tokens, when sent.</param>
/// <param name="Tools">The names of the tools offered.</param>
/// <param name="Streaming">True when a stream was asked for.</param>
/// <param name="ResponseFormat">The response format asked for, such as <c>json_schema</c>, when one was.</param>
/// <param name="HasImage">True when a message held an image.</param>
public sealed record WireChatRequest(IReadOnlyList<WireMessage> Messages, double? Temperature, double? TopP, int? MaxTokens, IReadOnlyList<string> Tools, bool Streaming, string? ResponseFormat, bool HasImage);

/// <summary>An embedding request as the provider received it.</summary>
/// <param name="Inputs">The inputs, in order.</param>
/// <param name="Dimensions">The width asked for, when one was.</param>
public sealed record WireEmbeddingRequest(IReadOnlyList<string> Inputs, int? Dimensions);

/// <summary>How a fixture scripts its provider's chat endpoint, in the provider's wire protocol.</summary>
public interface IChatWire
{
    /// <summary>The requests received, in order.</summary>
    IReadOnlyList<WireChatRequest> Requests { get; }

    /// <summary>Forgets what was scripted and received.</summary>
    void Reset();

    /// <summary>The next answer: a text, with the usage the provider reports.</summary>
    void Text(string text, int inputTokens, int outputTokens);

    /// <summary>The next answer, streamed in the chunks given, ending with the usage.</summary>
    void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens);

    /// <summary>The next answer: a call of a tool with JSON arguments.</summary>
    void ToolCall(string callId, string name, string argumentsJson);

    /// <summary>The next answer: reasoning, then the answer, in the way the provider sends reasoning.</summary>
    void Reasoning(string reasoning, string answer);

    /// <summary>The next answer: an error status, with a time to try again when given.</summary>
    void Error(int status, TimeSpan? retryAfter = null);

    /// <summary>The next answer comes after the delay.</summary>
    void Slow(TimeSpan delay);

    /// <summary>The next answer is a stream that cannot be read.</summary>
    void MalformedStream();
}

/// <summary>How a fixture scripts its provider's embedding endpoint.</summary>
public interface IEmbeddingWire
{
    /// <summary>The requests received, in order.</summary>
    IReadOnlyList<WireEmbeddingRequest> Requests { get; }

    /// <summary>Forgets what was scripted and received.</summary>
    void Reset();

    /// <summary>
    /// The next answer: one vector for each of the inputs, of the width given, whose first value is the input's position;
    /// the provider may list them in any order it marks.
    /// </summary>
    void Embeddings(int count, int dimensions, int inputTokens);

    /// <summary>The next answer: an error status, with a time to try again when given.</summary>
    void Error(int status, TimeSpan? retryAfter = null);
}

/// <summary>The fixture of <c>TCK-MODEL-CHAT</c>: a provider's chat factory, an instance on the scripted server, and a model.</summary>
public abstract class ChatModelFixture : ConformanceFixture
{
    /// <summary>The factory under test.</summary>
    public abstract IChatModelFactory Factory { get; }

    /// <summary>An instance that reaches the scripted server, with a valid credential and a timeout of <see cref="Timeout"/>.</summary>
    public abstract ProviderInstance Instance { get; }

    /// <summary>The model, with the capabilities the provider declares for it.</summary>
    public abstract ModelDescriptor Model { get; }

    /// <summary>The scripted provider.</summary>
    public abstract IChatWire Wire { get; }

    /// <summary>How long the instance waits for an answer.</summary>
    public virtual TimeSpan Timeout => TimeSpan.FromSeconds(10);

    /// <summary>
    /// False for a provider whose API takes no temperature or nucleus sampling value, as the Anthropic SDK pinned since
    /// WP-9.5 sends neither: the kit then checks the most output tokens alone.
    /// </summary>
    public virtual bool SamplingParameters => true;
}

/// <summary>The fixture of <c>TCK-MODEL-EMBED</c>.</summary>
public abstract class EmbeddingModelFixture : ConformanceFixture
{
    /// <summary>The factory under test.</summary>
    public abstract IEmbeddingModelFactory Factory { get; }

    /// <summary>An instance that reaches the scripted server, with a valid credential.</summary>
    public abstract ProviderInstance Instance { get; }

    /// <summary>The model, with its width and the widths it may be asked for.</summary>
    public abstract ModelDescriptor Model { get; }

    /// <summary>The scripted provider.</summary>
    public abstract IEmbeddingWire Wire { get; }

    /// <summary>False for a provider whose API reports no tokens for an embedding, as the Gemini API (WP-9.5).</summary>
    public virtual bool ReportsUsage => true;
}

/// <summary>
/// <c>TCK-MODEL-CHAT</c>: what every chat client of a provider plugin must do, against a scripted server speaking the
/// provider's protocol. A case for a capability runs only when the model declares it.
/// </summary>
/// <typeparam name="TFixture">The fixture.</typeparam>
public abstract class ChatModelConformanceTests<TFixture> : ConformanceTests<TFixture>
    where TFixture : ChatModelFixture
{
    /// <summary>Gives the kit its fixture, and resets the scripted server for the case.</summary>
    protected ChatModelConformanceTests(TFixture fixture)
        : base(fixture) => fixture?.Wire.Reset();

    private IChatClient Client() => Fixture.Factory.CreateChatClient(Fixture.Instance, Fixture.Model);

    [Fact]
    public async Task A_response__brings_the_text_and_the_usage()
    {
        Fixture.Wire.Text("The answer is four.", 12, 5);
        using var client = Client();

        var response = await client.GetResponseAsync("What is two and two?", cancellationToken: Cancellation);

        response.Text.Should().Be("The answer is four.");
        response.Usage!.InputTokenCount.Should().Be(12);
        response.Usage.OutputTokenCount.Should().Be(5);
        Fixture.Wire.Requests.Should().ContainSingle().Which.Streaming.Should().BeFalse();
    }

    [Fact]
    public async Task A_stream__yields_the_deltas_in_order_and_ends_with_the_usage()
    {
        Fixture.Wire.Stream(["The ", "answer ", "is ", "four."], 12, 4);
        using var client = Client();

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync("What is two and two?", cancellationToken: Cancellation))
        {
            updates.Add(update);
        }

        string.Concat(updates.Select(update => update.Text)).Should().Be("The answer is four.");
        updates.Where(update => update.Text.Length > 0).Select(update => update.Text).Should().Equal("The ", "answer ", "is ", "four.");
        var usage = updates.SelectMany(update => update.Contents).OfType<UsageContent>().Should().ContainSingle().Subject;
        usage.Details.OutputTokenCount.Should().Be(4);
        Fixture.Wire.Requests.Should().ContainSingle().Which.Streaming.Should().BeTrue();
    }

    [Fact]
    public async Task The_history__is_sent_in_order()
    {
        Fixture.Wire.Text("Fine.", 20, 1);
        using var client = Client();

        await client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, "Be brief."),
                new ChatMessage(ChatRole.User, "Hello."),
                new ChatMessage(ChatRole.Assistant, "Hello. How can I help?"),
                new ChatMessage(ChatRole.User, "How are you?"),
            ],
            cancellationToken: Cancellation);

        Fixture.Wire.Requests.Single().Messages.Should().Equal(
            new WireMessage("system", "Be brief."),
            new WireMessage("user", "Hello."),
            new WireMessage("assistant", "Hello. How can I help?"),
            new WireMessage("user", "How are you?"));
    }

    [Fact]
    public async Task Temperature_top_p_and_max_tokens__are_sent()
    {
        Fixture.Wire.Text("Fine.", 3, 1);
        using var client = Client();

        await client.GetResponseAsync("Hello.", new ChatOptions { Temperature = 0.25f, TopP = 0.9f, MaxOutputTokens = 77 }, Cancellation);

        var request = Fixture.Wire.Requests.Single();
        request.MaxTokens.Should().Be(77);
        if (Fixture.SamplingParameters)
        {
            request.Temperature.Should().BeApproximately(0.25, 0.001);
            request.TopP.Should().BeApproximately(0.9, 0.001);
        }
    }

    [Fact]
    public async Task A_tool_call__goes_round_and_its_result_reaches_the_provider()
    {
        Requires(Fixture.Model.Capabilities, ModelCapabilities.Tools);
        Fixture.Wire.ToolCall("call_7", "weather", """{"city":"Oslo"}""");
        Fixture.Wire.Text("It is sunny in Oslo.", 30, 6);
        using var client = Client();
        var tool = AIFunctionFactory.Create((string city) => $"sunny in {city}", "weather", "The weather of a city.");
        List<ChatMessage> messages = [new(ChatRole.User, "What is the weather in Oslo?")];

        var first = await client.GetResponseAsync(messages, new ChatOptions { Tools = [tool] }, Cancellation);
        var call = first.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        call.Name.Should().Be("weather");
        call.Arguments!["city"]!.ToString().Should().Be("Oslo");
        messages.AddRange(first.Messages);
        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "sunny in Oslo")]));
        var second = await client.GetResponseAsync(messages, new ChatOptions { Tools = [tool] }, Cancellation);

        second.Text.Should().Be("It is sunny in Oslo.");
        Fixture.Wire.Requests[0].Tools.Should().Equal("weather");
        Fixture.Wire.Requests[1].Messages.Should().Contain(message => message.Role == "tool" && message.Text.Contains("sunny in Oslo", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Structured_output__returns_JSON_that_meets_the_schema()
    {
        Requires(Fixture.Model.Capabilities, ModelCapabilities.StructuredOutput);
        Fixture.Wire.Text("""{"answer":4}""", 10, 4);
        using var client = Client();
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"answer":{"type":"integer"}},"required":["answer"],"additionalProperties":false}""");

        var response = await client.GetResponseAsync("What is two and two?", new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "sum") }, Cancellation);

        JsonElement.Parse(response.Text).GetProperty("answer").GetInt32().Should().Be(4);
        Fixture.Wire.Requests.Single().ResponseFormat.Should().Be("json_schema");
    }

    [Fact]
    public async Task An_image__is_sent_when_the_model_sees()
    {
        Requires(Fixture.Model.Capabilities, ModelCapabilities.Vision);
        Fixture.Wire.Text("A red square.", 90, 4);
        using var client = Client();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, [new TextContent("What is this?"), new DataContent(png, "image/png")])], cancellationToken: Cancellation);

        Fixture.Wire.Requests.Single().HasImage.Should().BeTrue();
    }

    [Fact]
    public async Task Reasoning__is_kept_apart_from_the_answer()
    {
        Requires(Fixture.Model.Capabilities, ModelCapabilities.Reasoning);
        Fixture.Wire.Reasoning("Two and two make four.", "Four.");
        using var client = Client();

        var response = await client.GetResponseAsync("What is two and two?", cancellationToken: Cancellation);

        var contents = response.Messages.SelectMany(message => message.Contents).ToList();
        string.Concat(contents.OfType<TextReasoningContent>().Select(content => content.Text)).Should().Be("Two and two make four.");
        response.Text.Should().Be("Four.");
    }

    [Fact]
    public async Task Cancellation__stops_the_request()
    {
        Fixture.Wire.Slow(TimeSpan.FromSeconds(20));
        using var client = Client();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(300));
        var started = TimeProvider.System.GetTimestamp();

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: cancellation.Token);

        await calling.Should().ThrowAsync<OperationCanceledException>();
        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(10));

        // The cancelled request can reach the server after the call gave up; the case waits for it, so that it takes no
        // answer the next case scripts.
        var waited = 0;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
        while (Fixture.Wire.Requests.Count == 0 && ++waited < 50);
    }

    [Fact]
    public async Task A_refused_credential__is_a_permanent_failure()
    {
        Fixture.Wire.Error(401);
        using var client = Client();

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_rate_limit__is_a_throttled_failure_with_the_providers_delay()
    {
        Fixture.Wire.Error(429, TimeSpan.FromSeconds(7));
        using var client = Client();

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        (await calling.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    public async Task A_server_error__is_a_transient_failure(int status)
    {
        Fixture.Wire.Error(status);
        using var client = Client();

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        var thrown = (await calling.Should().ThrowAsync<TransientPortException>()).Which;
        thrown.Should().NotBeOfType<ThrottledPortException>();
    }

    [Fact]
    public async Task A_timeout__is_a_transient_failure()
    {
        Fixture.Wire.Slow(Fixture.Timeout + TimeSpan.FromSeconds(3));
        using var client = Client();

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        (await calling.Should().ThrowAsync<TransientPortException>()).Which.Should().NotBeOfType<ThrottledPortException>();
    }

    [Fact]
    public async Task A_malformed_stream__is_a_permanent_failure_and_nothing_crashes()
    {
        Fixture.Wire.MalformedStream();
        using var client = Client();

        var reading = async () =>
        {
            await foreach (var _ in client.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation))
            {
            }
        };

        await reading.Should().ThrowAsync<PermanentPortException>();
    }
}

/// <summary><c>TCK-MODEL-EMBED</c>: what every embedding generator of a provider plugin must do.</summary>
/// <typeparam name="TFixture">The fixture.</typeparam>
public abstract class EmbeddingModelConformanceTests<TFixture> : ConformanceTests<TFixture>
    where TFixture : EmbeddingModelFixture
{
    /// <summary>Gives the kit its fixture, and resets the scripted server for the case.</summary>
    protected EmbeddingModelConformanceTests(TFixture fixture)
        : base(fixture) => fixture?.Wire.Reset();

    private IEmbeddingGenerator<string, Embedding<float>> Generator() => Fixture.Factory.CreateEmbeddingGenerator(Fixture.Instance, Fixture.Model);

    private int Width => Fixture.Model.EmbeddingDimensions ?? throw new InvalidOperationException("An embedding model of the kit declares its width.");

    [Fact]
    public async Task One_vector_per_input__in_the_order_of_the_inputs()
    {
        Fixture.Wire.Embeddings(3, Width, 9);
        using var generator = Generator();

        var embeddings = await generator.GenerateAsync(["first", "second", "third"], cancellationToken: Cancellation);

        embeddings.Select(embedding => (int)embedding.Vector.Span[0]).Should().Equal(0, 1, 2);
        Fixture.Wire.Requests.Single().Inputs.Should().Equal("first", "second", "third");
    }

    [Fact]
    public async Task The_vectors__have_the_declared_width()
    {
        Fixture.Wire.Embeddings(2, Width, 4);
        using var generator = Generator();

        var embeddings = await generator.GenerateAsync(["a", "b"], cancellationToken: Cancellation);

        embeddings.Should().OnlyContain(embedding => embedding.Vector.Length == Width);
    }

    [Fact]
    public async Task A_selectable_width__is_asked_for_and_honoured()
    {
        Assert.SkipUnless(Fixture.Model.SelectableDimensions is { Count: > 0 }, "The model has no widths to choose from.");
        var width = Fixture.Model.SelectableDimensions![0];
        Fixture.Wire.Embeddings(1, width, 2);
        using var generator = Generator();

        var embeddings = await generator.GenerateAsync(["a"], new EmbeddingGenerationOptions { Dimensions = width }, Cancellation);

        Fixture.Wire.Requests.Single().Dimensions.Should().Be(width);
        embeddings.Single().Vector.Length.Should().Be(width);
    }

    [Fact]
    public async Task The_usage__is_reported()
    {
        Assert.SkipUnless(Fixture.ReportsUsage, "The provider reports no usage for embeddings.");
        Fixture.Wire.Embeddings(2, Width, 11);
        using var generator = Generator();

        var embeddings = await generator.GenerateAsync(["a", "b"], cancellationToken: Cancellation);

        embeddings.Usage!.InputTokenCount.Should().Be(11);
    }

    [Fact]
    public async Task No_inputs__are_refused_without_a_request()
    {
        using var generator = Generator();

        var calling = () => generator.GenerateAsync([], cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<ArgumentException>();
        Fixture.Wire.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Errors__map_to_the_port_failures()
    {
        using var generator = Generator();
        Fixture.Wire.Error(401);
        Fixture.Wire.Error(429, TimeSpan.FromSeconds(3));
        Fixture.Wire.Error(503);

        var refused = () => generator.GenerateAsync(["a"], cancellationToken: Cancellation);
        await refused.Should().ThrowAsync<PermanentPortException>();
        (await refused.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(3));
        (await refused.Should().ThrowAsync<TransientPortException>()).Which.Should().NotBeOfType<ThrottledPortException>();
    }
}
