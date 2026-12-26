using System.Net;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;

namespace PrismRag.Plugins.Parsing.Media.Tests;

/// <summary>The Media plugin's own transcription client (C2.2): Prism Gateway serves no speech-to-text model.</summary>
[Trait("Category", "Unit")]
public sealed class TranscriptionTests
{
    private const string Answer = """{"text":"Good morning. The archive is down.","language":"english","duration":4.5,"segments":[{"start":0.0,"end":1.5,"text":"Good morning."},{"start":1.5,"end":4.5,"text":"The archive is down."}]}""";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void The_verbose_answer__gives_the_text_the_language_the_duration_and_the_segments()
    {
        var transcript = HttpSpeechToText.Parse(Answer);

        transcript.Text.Should().Be("Good morning. The archive is down.");
        transcript.Language.Should().Be("english");
        transcript.Duration.Should().Be(TimeSpan.FromSeconds(4.5));
        transcript.Segments!.Select(segment => (segment.Start.TotalSeconds, segment.Text)).Should().Equal((0.0, "Good morning."), (1.5, "The archive is down."));
    }

    [Fact]
    public async Task A_transcription__posts_the_audio_with_the_model_and_the_key__to_the_configured_endpoint()
    {
        var transport = new Transport(HttpStatusCode.OK, Answer);
        var speech = new HttpSpeechToText(new Clients(transport), Options());

        using var audio = new MemoryStream([1, 2, 3]);
        await speech.TranscribeAsync(audio, new TranscriptionOptions { MediaType = "audio/wav", Language = "en", Prompt = "Arden" }, Cancellation);

        transport.Request!.RequestUri.Should().Be(new Uri("https://speech.example/v1/audio/transcriptions"));
        transport.Request.Headers.Authorization!.Parameter.Should().Be("key-1");
        transport.Body.Should().Contain("whisper-1").And.Contain("verbose_json").And.Contain("Arden").And.Contain("name=language");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task A_refusal__is_a_failure_that_may_pass_or_not_by_its_status(HttpStatusCode status, bool mayPass)
    {
        var speech = new HttpSpeechToText(new Clients(new Transport(status, "{}")), Options());

        using var audio = new MemoryStream([1]);
        var act = () => speech.TranscribeAsync(audio, null, Cancellation);

        var failure = (await act.Should().ThrowAsync<Exception>()).Which;
        (failure is PrismRag.Abstractions.Errors.TransientPortException).Should().Be(mayPass);
    }

    [Fact]
    public async Task With_its_own_service__the_audio_parser_needs_no_document_models()
    {
        var parser = new AudioParser(new Clients(new Transport(HttpStatusCode.OK, Answer)), Options());

        var document = await Media.ParseAsync(parser, Media.Wave(4), "wav");

        document.Blocks.OfType<MediaSegmentBlock>().Select(block => block.Text).Should().Equal("Good morning.", "The archive is down.");
        document.Info.Language.Should().Be("english");
    }

    private static MediaParsingOptions Options() => new() { TranscriptionEndpoint = new Uri("https://speech.example/v1/"), TranscriptionApiKey = "key-1" };

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Transport(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
