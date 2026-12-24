using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Conformance;
using PrismRag.Plugins.Models.OpenAI.Common;

namespace PrismRag.Plugins.Models.OpenAI.Tests;

[Trait("Category", "Unit")]
public sealed class OpenAIProviderPluginTests : IDisposable
{
    private readonly OpenAIScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public void The_descriptor__has_a_valid_settings_schema_and_the_providers_capabilities()
    {
        var descriptor = _script.Plugin.Descriptor;

        descriptor.Id.Should().Be("openai");
        descriptor.SettingsSchema.Root.GetProperty("type").GetString().Should().Be("object");
        descriptor.SettingsSchema.Root.GetProperty("properties").EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo("organisation", "project", "timeoutSeconds", "requestsPerMinute", "tokensPerMinute");
        descriptor.Capabilities.Supports(ModelCapabilities.Chat | ModelCapabilities.Embedding | ModelCapabilities.SpeechToText | ModelCapabilities.TextToSpeech).Should().BeTrue();
    }

    [Fact]
    public void The_preset_catalogue__loads_with_capabilities_and_context_sizes()
    {
        var presets = _script.Plugin.Presets;

        presets.Should().Contain(model => model.Name == "gpt-4o" && model.Capabilities.Supports(ModelCapabilities.Chat | ModelCapabilities.Tools | ModelCapabilities.Vision) && model.ContextWindow == 128000);
        presets.Should().Contain(model => model.Name == "text-embedding-3-small" && model.EmbeddingDimensions == 1536 && model.SelectableDimensions!.Contains(512));
        presets.Should().OnlyContain(model => model.Capabilities != ModelCapabilities.None);
        presets.Select(model => model.Name).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task The_listing__names_the_models_and_reads_their_kind_from_the_name()
    {
        _script.Wire.ModelList("gpt-4o", "text-embedding-3-large", "whisper-1", "tts-1", "dall-e-3");

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Select(model => model.Name).Should().Equal("dall-e-3", "gpt-4o", "text-embedding-3-large", "tts-1", "whisper-1");
        listed.Single(model => model.Name == "text-embedding-3-large").Capabilities.Should().Be(ModelCapabilities.Embedding);
        listed.Single(model => model.Name == "whisper-1").Capabilities.Should().Be(ModelCapabilities.SpeechToText);
        listed.Single(model => model.Name == "tts-1").Capabilities.Should().Be(ModelCapabilities.TextToSpeech);
        listed.Single(model => model.Name == "gpt-4o").Capabilities.Should().Be(ModelCapabilities.None, "the presets say what a chat model can do");
    }

    [Fact]
    public async Task A_listing_that_fails__is_a_port_failure()
    {
        _script.Wire.ModelListError(503);

        var listing = () => _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        await listing.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task A_connection_check__succeeds_with_the_key__and_fails_without_quoting_it()
    {
        _script.Wire.ModelList("gpt-4o");
        _script.Wire.ModelListError(401);

        var passed = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);
        var refused = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        passed.Succeeded.Should().BeTrue();
        passed.Latency.Should().NotBeNull();
        refused.Succeeded.Should().BeFalse();
        refused.Message.Should().Contain("refused the credentials").And.NotContain(OpenAIScript.Key);
        _script.Wire.Received.Should().OnlyContain(request => request.Headers["Authorization"] == $"Bearer {OpenAIScript.Key}");
    }

    [Fact]
    public async Task An_instance_without_a_credential__sends_no_key__and_its_organisation_and_project()
    {
        var instance = _script.Instance with { Credential = null, Settings = new Dictionary<string, string> { ["organisation"] = "org-7", ["project"] = "proj-3" } };
        _script.Wire.ModelList("gpt-4o");

        await _script.Plugin.ListModelsAsync(instance, Cancellation);

        var request = _script.Wire.Received.Single();
        request.Headers.Should().NotContainKey("Authorization");
        request.Headers["OpenAI-Organization"].Should().Be("org-7");
        request.Headers["OpenAI-Project"].Should().Be("proj-3");
    }

    [Fact]
    public async Task A_key_missing_from_the_store__is_a_permanent_failure()
    {
        var instance = _script.Instance with { Credential = new PrismRag.Abstractions.Security.SecretRef("secret://nowhere") };

        var listing = () => _script.Plugin.ListModelsAsync(instance, Cancellation);

        await listing.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Speech__is_transcribed_with_its_segments()
    {
        _script.Wire.Raw("/audio/transcriptions", new ScriptedHttpResponse(200, """
            {"task":"transcribe","language":"english","duration":2.5,"text":"Hello there.","segments":[{"id":0,"seek":0,"start":0.0,"end":2.5,"text":"Hello there.","tokens":[1],"temperature":0.0,"avg_logprob":-0.1,"compression_ratio":1.0,"no_speech_prob":0.0}]}
            """));
        var transcriber = _script.Plugin.CreateSpeechToText(_script.Instance, new ModelDescriptor("whisper-1", ModelCapabilities.SpeechToText));

        var transcript = await transcriber.TranscribeAsync(new MemoryStream([1, 2, 3]), new PrismRag.Abstractions.Models.TranscriptionOptions { Language = "en", MediaType = "audio/wav" }, Cancellation);

        transcript.Text.Should().Be("Hello there.");
        transcript.Duration.Should().Be(TimeSpan.FromSeconds(2.5));
        transcript.Segments.Should().ContainSingle().Which.End.Should().Be(TimeSpan.FromSeconds(2.5));
        _script.Wire.Received.Single().Body.Should().Contain("audio.wav");
    }

    [Fact]
    public async Task Text__is_synthesised_in_the_format_asked_for()
    {
        _script.Wire.Raw("/audio/speech", new ScriptedHttpResponse(200, "RIFF-audio", "audio/wav"));
        var synthesiser = _script.Plugin.CreateTextToSpeech(_script.Instance, new ModelDescriptor("tts-1", ModelCapabilities.TextToSpeech));

        var chunks = new List<AudioChunk>();
        await foreach (var chunk in synthesiser.SynthesizeAsync("Hello.", new SpeechOptions { MediaType = "audio/wav", Voice = "nova" }, Cancellation))
        {
            chunks.Add(chunk);
        }

        chunks.Should().ContainSingle().Which.MediaType.Should().Be("audio/wav");
        _script.Wire.Received.Single().Body.Should().Contain("\"voice\":\"nova\"").And.Contain("\"response_format\":\"wav\"");
    }

    [Fact]
    public async Task Speech_failures__map_to_the_port_failures()
    {
        _script.Wire.Raw("/audio/transcriptions", new ScriptedHttpResponse(500, "{}"));
        _script.Wire.Raw("/audio/speech", new ScriptedHttpResponse(401, "{}"));
        var transcribing = () => _script.Plugin.CreateSpeechToText(_script.Instance, new ModelDescriptor("whisper-1", ModelCapabilities.SpeechToText)).TranscribeAsync(new MemoryStream([1]), null, Cancellation);
        var speaking = async () =>
        {
            await foreach (var _ in _script.Plugin.CreateTextToSpeech(_script.Instance, new ModelDescriptor("tts-1", ModelCapabilities.TextToSpeech)).SynthesizeAsync("Hi.", null, Cancellation))
            {
            }
        };

        await transcribing.Should().ThrowAsync<TransientPortException>();
        await speaking.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public void The_plugin__registers_the_provider()
    {
        var services = new ServiceCollection();
        var builder = Substitute.For<IPluginBuilder>();
        builder.Services.Returns(services);

        new ModelsOpenAIPlugin().Register(builder);

        builder.Received(1).AddModelProvider<OpenAIProviderPlugin>();
        services.Should().Contain(service => service.ServiceType == typeof(OpenAIConnection));
        new ModelsOpenAIPlugin().Manifest.Id.Should().Be(ModelsOpenAIPlugin.PluginId);
    }
}

[Trait("Category", "Unit")]
public sealed class OpenAIErrorMapperTests
{
    private static ClientResultException Failure(int status, params (string Name, string Value)[] headers)
    {
        var response = new ScriptedResponse(status, headers);
        return new ClientResultException(response);
    }

    [Fact]
    public void A_delay__is_read_in_milliseconds_seconds_or_as_a_date()
    {
        OpenAIErrorMapper.RetryAfter(Failure(429, ("retry-after-ms", "1500"))).Should().Be(TimeSpan.FromMilliseconds(1500));
        OpenAIErrorMapper.RetryAfter(Failure(429, ("Retry-After", "4"))).Should().Be(TimeSpan.FromSeconds(4));
        var at = new FakeTime(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        OpenAIErrorMapper.RetryAfter(Failure(429, ("Retry-After", "Fri, 27 Nov 2026 12:00:10 GMT")), at).Should().Be(TimeSpan.FromSeconds(10));
        OpenAIErrorMapper.RetryAfter(Failure(429, ("Retry-After", "Fri, 27 Nov 2026 11:00:00 GMT")), at).Should().Be(TimeSpan.Zero);
        OpenAIErrorMapper.RetryAfter(Failure(429)).Should().BeNull();
        OpenAIErrorMapper.RetryAfter(new InvalidOperationException()).Should().BeNull();
    }

    [Fact]
    public void Each_kind_of_failure__maps_to_its_port_failure()
    {
        var none = CancellationToken.None;
        OpenAIErrorMapper.Map(Failure(400), none).Should().BeOfType<PermanentPortException>();
        OpenAIErrorMapper.Map(Failure(403), none).Should().BeOfType<AuthenticationPortException>();
        OpenAIErrorMapper.Map(Failure(429), none).Should().BeOfType<ThrottledPortException>().Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
        OpenAIErrorMapper.Map(Failure(408), none).Should().BeOfType<TimeoutPortException>();
        OpenAIErrorMapper.Map(new HttpRequestException("guarded", new PermanentPortException("private")), none).Should().BeOfType<PermanentPortException>();
        OpenAIErrorMapper.Map(new HttpRequestException("down", null, HttpStatusCode.BadGateway), none).Should().BeOfType<TransientPortException>();
        OpenAIErrorMapper.Map(new HttpRequestException("refused"), none).Should().BeOfType<TransientPortException>();
        OpenAIErrorMapper.Map(new IOException("reset"), none).Should().BeOfType<TransientPortException>();
        OpenAIErrorMapper.Map(new TimeoutException(), none).Should().BeOfType<TimeoutPortException>();
        OpenAIErrorMapper.Map(new System.Text.Json.JsonException(), none).Should().BeOfType<PermanentPortException>();
        OpenAIErrorMapper.Map(new PermanentPortException("kept"), none).Should().BeNull("a port failure stays as it is");
        OpenAIErrorMapper.Map(new NotSupportedException(), none).Should().BeNull();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        OpenAIErrorMapper.Map(new OperationCanceledException(), cancelled.Token).Should().BeNull("the caller's cancellation stays a cancellation");
    }

    [Fact]
    public void The_timeout__comes_from_the_instance_or_the_default()
    {
        var instance = new ProviderInstance { Id = "i", ProviderId = "openai" };

        OpenAIConnection.TimeoutOf(instance).Should().Be(OpenAIConnection.DefaultTimeout);
        OpenAIConnection.TimeoutOf(instance with { Settings = new Dictionary<string, string> { ["timeoutSeconds"] = "9" } }).Should().Be(TimeSpan.FromSeconds(9));
        OpenAIConnection.TimeoutOf(instance with { Settings = new Dictionary<string, string> { ["timeoutSeconds"] = "soon" } }).Should().Be(OpenAIConnection.DefaultTimeout);
    }

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ScriptedResponse(int status, (string Name, string Value)[] headers) : PipelineResponse
    {
        private readonly ScriptedHeaders _headers = new(headers);

        public override int Status => status;

        public override string ReasonPhrase => "Scripted";

        public override Stream? ContentStream { get; set; } = new MemoryStream();

        public override BinaryData Content => BinaryData.FromString("{}");

        protected override PipelineResponseHeaders HeadersCore => _headers;

        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Content);

        public override void Dispose()
        {
        }
    }

    private sealed class ScriptedHeaders((string Name, string Value)[] headers) : PipelineResponseHeaders
    {
        public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() => headers.Select(header => new KeyValuePair<string, string>(header.Name, header.Value)).GetEnumerator();

        public override bool TryGetValue(string name, out string? value)
        {
            value = headers.FirstOrDefault(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase)).Value;
            return value is not null;
        }

        public override bool TryGetValues(string name, out IEnumerable<string>? values)
        {
            values = TryGetValue(name, out var value) ? [value!] : null;
            return values is not null;
        }
    }
}
