using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.Shared;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.Anthropic.Tests;

/// <summary>
/// What the model plugins on a vendor's SDK share (WP-9.5), as this test project's plugin builds it, against scripted handlers
/// only: the port failure each HTTP status and each exception becomes, the key put on each request from one reveal, the
/// delay an answer asks for, the provider's own words from its error body, and the wrappers that map a client's errors.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ProviderSharedTests : IDisposable
{
    private const string Provider = "Scripted";

    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    [Theory]
    [InlineData(401, typeof(AuthenticationPortException))]
    [InlineData(403, typeof(AuthenticationPortException))]
    [InlineData(429, typeof(ThrottledPortException))]
    [InlineData(408, typeof(TimeoutPortException))]
    [InlineData(500, typeof(TransientPortException))]
    [InlineData(529, typeof(TransientPortException))]
    [InlineData(400, typeof(PermanentPortException))]
    [InlineData(404, typeof(PermanentPortException))]
    public void FromStatus__is_the_failure_the_status_means(int status, Type expected) =>
        ProviderErrors.FromStatus(Provider, status, null).Should().BeOfType(expected);

    [Fact]
    public void FromStatus__keeps_the_delay_asked_for__or_a_second__and_shortens_the_provider_s_words()
    {
        var asked = (ThrottledPortException)ProviderErrors.FromStatus(Provider, 429, TimeSpan.FromSeconds(7));
        var unsaid = (ThrottledPortException)ProviderErrors.FromStatus(Provider, 429, null, string.Empty);
        var wordy = ProviderErrors.FromStatus(Provider, 400, null, new string('w', 400));

        asked.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
        unsaid.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
        unsaid.Message.Should().Be("Scripted is limiting requests.");
        wordy.Message.Should().EndWith(new string('w', 300) + "…");
    }

    [Fact]
    public void Map__leaves_a_port_failure__and_finds_one_however_deep_the_SDK_wrapped_it()
    {
        var port = new TransientPortException("down");

        ProviderErrors.Map(Provider, port, CancellationToken.None).Should().BeNull();
        ProviderErrors.Map(Provider, new InvalidOperationException("outer", new HttpRequestException("middle", port)), CancellationToken.None).Should().BeSameAs(port);
    }

    [Fact]
    public void Map__a_call_the_caller_cancelled__stays_a_cancellation()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        ProviderErrors.Map(Provider, new OperationCanceledException(), cancelled.Token).Should().BeNull();
        ProviderErrors.Map(Provider, new HttpRequestException("aborted"), cancelled.Token).Should().BeOfType<OperationCanceledException>();
    }

    [Fact]
    public void Map__takes_the_SDK_s_mapping_first()
    {
        var mapped = new AuthenticationPortException("refused");

        ProviderErrors.Map(Provider, new IOException("broken"), CancellationToken.None, _ => mapped).Should().BeSameAs(mapped);
        ProviderErrors.Map(Provider, new IOException("broken"), CancellationToken.None, _ => null).Should().BeOfType<TransientPortException>();
    }

    public static TheoryData<Exception, Type?> Thrown => new()
    {
        { new TaskCanceledException("slow"), typeof(TimeoutPortException) },
        { new TimeoutException("slow"), typeof(TimeoutPortException) },
        { new HttpRequestException("refused"), typeof(TransientPortException) },
        { new IOException("reset"), typeof(TransientPortException) },
        { new JsonException("bad"), typeof(PermanentPortException) },
        { new FormatException("bad"), typeof(PermanentPortException) },
        { new InvalidOperationException("odd", new FormatException("bad")), typeof(PermanentPortException) },
        { new InvalidOperationException("odd"), typeof(PermanentPortException) },
        { new ArgumentOutOfRangeException("index"), typeof(PermanentPortException) },
        { new KeyNotFoundException("field"), typeof(PermanentPortException) },
        { new NotSupportedException("a bug"), null },
    };

    [Theory]
    [MemberData(nameof(Thrown))]
    public void Map__turns_what_HTTP_and_the_SDK_throw_into_a_port_failure__or_leaves_a_bug(Exception thrown, Type? expected)
    {
        var mapped = ProviderErrors.Map(Provider, thrown, CancellationToken.None);

        if (expected is null)
        {
            mapped.Should().BeNull();
        }
        else
        {
            mapped.Should().BeOfType(expected);
        }
    }

    [Fact]
    public void Map_of_the_plugin__reads_the_SDK_s_own_exceptions()
    {
        var refused = new AnthropicApiException("refused", new HttpRequestException("401")) { StatusCode = HttpStatusCode.Unauthorized, ResponseBody = "{}" };
        var invalid = new AnthropicInvalidDataException("bad", new JsonException("bad"));
        var io = new AnthropicIOException("reset", new HttpRequestException("reset"));
        var sse = new AnthropicSseException("stream broke", new InvalidDataException("odd"));

        AnthropicProviderPlugin.Map(refused, CancellationToken.None).Should().BeOfType<AuthenticationPortException>();
        AnthropicProviderPlugin.Map(invalid, CancellationToken.None).Should().BeOfType<PermanentPortException>();
        AnthropicProviderPlugin.Map(io, CancellationToken.None).Should().BeOfType<TransientPortException>();
        AnthropicProviderPlugin.Map(sse, CancellationToken.None).Should().BeOfType<PermanentPortException>("a stream error of no known type cannot be read");
    }

    [Theory]
    [InlineData("overloaded_error", typeof(TransientPortException))]
    [InlineData("api_error", typeof(TransientPortException))]
    [InlineData("rate_limit_error", typeof(ThrottledPortException))]
    [InlineData("invalid_request_error", typeof(PermanentPortException))]
    public void Map_of_the_plugin__a_stream_error__is_the_failure_its_type_means(string type, Type expected)
    {
        using var body = JsonDocument.Parse($$"""{ "type": "error", "error": { "type": "{{type}}", "message": "while answering" } }""");
        var sse = new AnthropicSseException("stream broke", null!) { Body = body.RootElement.Clone() };

        AnthropicProviderPlugin.Map(sse, CancellationToken.None).Should().BeOfType(expected);
    }

    [Fact]
    public async Task Handler__puts_the_key_in_its_header_from_one_reveal__and_passes_a_success_through()
    {
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "scripted-key", "key-scripted-test-only", Cancellation);
        var inner = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var invoker = new HttpMessageInvoker(new ProviderHttpHandler(Provider, _secrets, credential, ProviderHttpHandler.Header("Authorization", "Bearer")) { InnerHandler = inner });

        for (var call = 0; call < 2; call++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://provider.example.test/models");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer set-per-request");
            using var response = await invoker.SendAsync(request, Cancellation);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        inner.Authorizations.Should().Equal("Bearer key-scripted-test-only", "Bearer key-scripted-test-only");
    }

    [Fact]
    public async Task Handler__without_a_credential__sends_the_request_as_it_is()
    {
        var inner = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var invoker = new HttpMessageInvoker(new ProviderHttpHandler(Provider, _secrets, null, ProviderHttpHandler.Header("x-api-key")) { InnerHandler = inner });
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://provider.example.test/models");

        using var response = await invoker.SendAsync(request, Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Authorizations.Should().Equal([null]);
    }

    [Fact]
    public async Task Handler__a_key_that_cannot_be_read__is_a_permanent_failure__and_is_read_again_next_time()
    {
        var missing = new SecretRef("mem:platform:never-stored");
        var store = Substitute.For<ISecretStore>();
        store.RevealAsync(missing, Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<string>(new PermanentPortException("There is no secret for this reference.")));
        var inner = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var invoker = new HttpMessageInvoker(new ProviderHttpHandler(Provider, store, missing, ProviderHttpHandler.Header("x-api-key")) { InnerHandler = inner });

        async Task SendAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://provider.example.test/models");
            using var response = await invoker.SendAsync(request, Cancellation);
        }

        (await FluentActions.Awaiting(SendAsync).Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        await FluentActions.Awaiting(SendAsync).Should().ThrowAsync<HttpRequestException>();
        inner.Authorizations.Should().BeEmpty("no request goes without its key");
        await store.Received(2).RevealAsync(missing, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handler__a_store_that_throws_before_it_returns_a_task__fails_as_one_whose_task_fails()
    {
        var missing = new SecretRef("mem:platform:never-stored");
        var store = Substitute.For<ISecretStore>();
        store.RevealAsync(missing, Arg.Any<CancellationToken>()).Returns<Task<string>>(_ => throw new PermanentPortException("There is no secret for this reference."));
        var inner = new Scripted(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var invoker = new HttpMessageInvoker(new ProviderHttpHandler(Provider, store, missing, ProviderHttpHandler.Header("x-api-key")) { InnerHandler = inner });

        async Task SendAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://provider.example.test/models");
            using var response = await invoker.SendAsync(request, Cancellation);
        }

        (await FluentActions.Awaiting(SendAsync).Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<PermanentPortException>();
        await FluentActions.Awaiting(SendAsync).Should().ThrowAsync<HttpRequestException>();
        inner.Authorizations.Should().BeEmpty("no request goes without its key");
        await store.Received(2).RevealAsync(missing, Arg.Any<CancellationToken>());
    }

    public static TheoryData<string, string?> ErrorBodies => new()
    {
        { """{ "error": { "type": "invalid_request_error", "message": "max_tokens is too large" } }""", "max_tokens is too large" },
        { """{ "message": "quota exhausted" }""", "quota exhausted" },
        { """{ "error": "plain words" }""", null },
        { """[ "not", "an", "object" ]""", null },
        { "<html>Bad gateway</html>", null },
    };

    [Theory]
    [MemberData(nameof(ErrorBodies))]
    public async Task Handler__an_error_status__is_its_port_failure__with_the_provider_s_own_words_when_it_has_any(string body, string? words)
    {
        var failure = await FailureOfAsync(() => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        failure.Should().BeOfType<PermanentPortException>();
        if (words is null)
        {
            failure.Message.Should().Be("Scripted refused the request (400).");
        }
        else
        {
            failure.Message.Should().EndWith(words);
        }
    }

    [Fact]
    public async Task Handler__takes_the_delay_from_the_milliseconds_header__the_retry_header__or_the_body()
    {
        var milliseconds = (ThrottledPortException)await FailureOfAsync(() => Throttled(response => response.Headers.TryAddWithoutValidation("retry-after-ms", "1500")));
        var seconds = (ThrottledPortException)await FailureOfAsync(() => Throttled(response => response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(9))));
        var inBody = (ThrottledPortException)await FailureOfAsync(() => Throttled(_ => { }), _ => TimeSpan.FromSeconds(4));
        var badMilliseconds = (ThrottledPortException)await FailureOfAsync(() => Throttled(response => response.Headers.TryAddWithoutValidation("retry-after-ms", "-5")));

        milliseconds.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(1500));
        seconds.RetryAfter.Should().Be(TimeSpan.FromSeconds(9));
        inBody.RetryAfter.Should().Be(TimeSpan.FromSeconds(4));
        badMilliseconds.RetryAfter.Should().Be(TimeSpan.FromSeconds(1), "a delay that is no delay is not taken");
    }

    [Fact]
    public void RetryAfter__a_date_in_the_past_is_no_wait__and_one_in_the_future_is_the_time_to_it()
    {
        using var past = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        past.Headers.RetryAfter = new RetryConditionHeaderValue(TimeProvider.System.GetUtcNow().AddMinutes(-5));
        using var future = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        future.Headers.RetryAfter = new RetryConditionHeaderValue(TimeProvider.System.GetUtcNow().AddHours(1));
        using var none = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        ProviderHttpHandler.RetryAfter(past).Should().Be(TimeSpan.Zero);
        ProviderHttpHandler.RetryAfter(future).Should().BeGreaterThan(TimeSpan.FromMinutes(55));
        ProviderHttpHandler.RetryAfter(none).Should().BeNull();
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData("  ", 100)]
    [InlineData("soon", 100)]
    [InlineData("0", 100)]
    [InlineData(" 45 ", 45)]
    public void Timeout__is_the_instance_s_setting__or_a_hundred_seconds(string? setting, int seconds)
    {
        var settings = setting is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [ProviderHttp.TimeoutSetting] = setting };

        ProviderHttp.TimeoutOf(Instance(settings)).Should().Be(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public void Client__from_the_host_s_factory_or_on_its_own__has_the_instance_s_timeout()
    {
        var instance = Instance(new Dictionary<string, string> { [ProviderHttp.TimeoutSetting] = "12" });
        var factory = Substitute.For<IProviderHttpClientFactory>();
        using var fromFactoryHandler = new ProviderHttpHandler(Provider, _secrets, null, null);
        using var made = Substitute.For<HttpClient>();
        factory.CreateClient(instance, fromFactoryHandler).Returns(made);
        using var ownHandler = new ProviderHttpHandler(Provider, _secrets, null, null);

        using var fromFactory = ProviderHttp.Client(instance, factory, fromFactoryHandler);
        using var own = ProviderHttp.Client(instance, null, ownHandler);

        fromFactory.Should().BeSameAs(made);
        fromFactory.Timeout.Should().Be(TimeSpan.FromSeconds(12));
        own.Timeout.Should().Be(TimeSpan.FromSeconds(12));
        ownHandler.InnerHandler.Should().BeOfType<SocketsHttpHandler>();
    }

    [Fact]
    public async Task Embedding_generator__refuses_an_empty_request__maps_a_failure__and_disposes_what_it_owns()
    {
        var owned = new Disposable();
        var inner = new FailingGenerator(new IOException("reset"));
        var generator = new ProviderErrorEmbeddingGenerator(inner, AnthropicProviderPlugin.Map, owned);

        var empty = () => generator.GenerateAsync([], cancellationToken: Cancellation);
        var failing = () => generator.GenerateAsync(Enumerate("a", "b"), cancellationToken: Cancellation);
        generator.Dispose();

        await empty.Should().ThrowAsync<ArgumentException>();
        await failing.Should().ThrowAsync<TransientPortException>();
        inner.Received.Should().Equal("a", "b");
        owned.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Chat_client__maps_a_stream_that_fails_to_start__and_disposes_what_it_owns()
    {
        var owned = new Disposable();
        using var client = new ProviderErrorChatClient(new FailingChat(new HttpRequestException("refused")), AnthropicProviderPlugin.Map, owned);

        var streaming = async () => await client.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation).ToListAsync(Cancellation);
        var answering = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        await streaming.Should().ThrowAsync<TransientPortException>();
        await answering.Should().ThrowAsync<TransientPortException>();
        client.Dispose();
        owned.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Check__a_port_failure_the_map_leaves__is_the_check_s_failure()
    {
        var failed = await ProviderChecks.CheckAsync(_ => throw new AuthenticationPortException("Scripted refused the credentials (401)."), AnthropicProviderPlugin.Map, Cancellation);
        var passed = await ProviderChecks.CheckAsync(_ => Task.CompletedTask, AnthropicProviderPlugin.Map, Cancellation);

        failed.Should().BeEquivalentTo(new { Succeeded = false, Message = "Scripted refused the credentials (401)." });
        passed.Succeeded.Should().BeTrue();
    }

    private static IEnumerable<string> Enumerate(params string[] values)
    {
        foreach (var value in values)
        {
            yield return value;
        }
    }

    private static HttpResponseMessage Throttled(Action<HttpResponseMessage> configure)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
        configure(response);
        return response;
    }

    private static ProviderInstance Instance(IReadOnlyDictionary<string, string> settings) => new()
    {
        Id = "scripted",
        ProviderId = AnthropicProviderPlugin.ProviderId,
        Settings = settings,
    };

    private async Task<Exception> FailureOfAsync(Func<HttpResponseMessage> answer, Func<string, TimeSpan?>? retryDelayInBody = null)
    {
        using var invoker = new HttpMessageInvoker(new ProviderHttpHandler(Provider, _secrets, null, null, retryDelayInBody) { InnerHandler = new Scripted(_ => answer()) });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://provider.example.test/messages");
        var sending = async () =>
        {
            using var response = await invoker.SendAsync(request, Cancellation);
        };
        return (await sending.Should().ThrowAsync<HttpRequestException>()).Which.InnerException!;
    }

    /// <summary>Answers each request as the test says, and keeps the authorisation each carried.</summary>
    private sealed class Scripted(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string?> Authorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.TryGetValues("Authorization", out var values) ? string.Join(",", values)
                : request.Headers.TryGetValues("x-api-key", out var keys) ? string.Join(",", keys) : null);
            return Task.FromResult(answer(request));
        }
    }

    private sealed class Disposable : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed class FailingGenerator(Exception failure) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string> Received { get; } = [];

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Received.AddRange(values);
            throw failure;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class FailingChat(Exception failure) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw failure;

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw failure;

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
