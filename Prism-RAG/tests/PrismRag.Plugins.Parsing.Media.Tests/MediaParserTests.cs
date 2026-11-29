using System.Buffers.Binary;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Media.Tests;

internal static class Media
{
    public static byte[] Png(int width = 40, int height = 20)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    /// <summary>A WAV of 16-bit mono PCM at 1 kHz: loud everywhere but in the quiet stretches given, in seconds.</summary>
    public static byte[] Wave(double seconds, params (double From, double To)[] quiet)
    {
        const int rate = 1000;
        var samples = (int)(seconds * rate);
        var bytes = new byte[44 + (samples * 2)];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        "WAVE"u8.CopyTo(bytes.AsSpan(8));
        "fmt "u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), rate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), (uint)(samples * 2));
        for (var index = 0; index < samples; index++)
        {
            var time = (double)index / rate;
            var silent = quiet.Any(span => time >= span.From && time < span.To);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + (index * 2)), silent ? (short)0 : (short)(index % 2 == 0 ? 12000 : -12000));
        }

        return bytes;
    }

    public static ParserOptions Settings(string json) => new() { Settings = JsonDocument.Parse(json).RootElement };

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, byte[] content, string extension, ParserOptions? options = null, IParserModels? models = null)
    {
        using var stream = new MemoryStream(content);
        return await parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo($"file.{extension}", extension, content.Length), Content = stream, Options = options ?? new ParserOptions(), Models = models },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }
}

/// <summary>Reads the text the test gives it, as a layout analyser would recognise it.</summary>
internal sealed class ReadingAnalyzer(params string[] lines) : ILayoutAnalyzer
{
    public int Calls { get; private set; }

    public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "reading", DisplayName = "Reading" };

    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken)
    {
        Calls++;
        options.RecogniseText.Should().BeTrue();
        return Task.FromResult(new PageLayout(page.PageIndex, [.. lines.Select((line, index) => new LayoutRegion(LayoutRegionKind.Text, new BoundingBox(0, index * 10, 40, (index * 10) + 8), 0.9) { Text = line, ReadingOrder = index })]));
    }
}

[Trait("Category", "Unit")]
public sealed class ImageParserTests
{
    private readonly InMemoryBlobStore _blobs = new();

    [Fact]
    public async Task Ocr_only__gives_one_figure_with_the_recognised_text()
    {
        var analyzer = new ReadingAnalyzer("Quarterly sales", "rose by 12 %");

        var document = await Media.ParseAsync(new ImageParser([analyzer], _blobs), Media.Png(), "png");

        var figure = document.Blocks.Should().ContainSingle().Which.Should().BeOfType<FigureBlock>().Subject;
        figure.OcrText.Should().Be("Quarterly sales\nrose by 12 %");
        var image = document.Images.Single();
        (image.Id, image.MediaType, image.Width, image.Height).Should().Be((figure.ImageId, "image/png", 40, 20));
        (await _blobs.HeadAsync(image.Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Fact]
    public async Task Vision_only__keeps_the_figure_for_the_vision_model_without_recognising_text()
    {
        var analyzer = new ReadingAnalyzer("never read");

        var document = await Media.ParseAsync(new ImageParser([analyzer], _blobs), Media.Png(), "png", Media.Settings("""{"ocr":false,"vision":{"enabled":true}}"""));

        document.Blocks.OfType<FigureBlock>().Single().OcrText.Should().BeNull();
        analyzer.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Both__recognise_the_text_and_keep_the_figure_for_description()
    {
        var document = await Media.ParseAsync(new ImageParser([new ReadingAnalyzer("Label")], _blobs), Media.Png(), "png", Media.Settings("""{"ocr":true,"vision":{"enabled":true}}"""));

        document.Blocks.OfType<FigureBlock>().Single().OcrText.Should().Be("Label");
    }

    [Fact]
    public async Task Neither__is_refused_as_settings_that_read_nothing()
    {
        var act = () => Media.ParseAsync(new ImageParser([new ReadingAnalyzer()], _blobs), Media.Png(), "png", Media.Settings("""{"ocr":false}"""));

        (await act.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("at least one");
    }

    [Fact]
    public async Task Ocr_without_an_analyser__is_refused_unless_vision_describes_the_image()
    {
        var refused = () => Media.ParseAsync(new ImageParser([], _blobs), Media.Png(), "png");
        var described = await Media.ParseAsync(new ImageParser([], _blobs), Media.Png(), "png", Media.Settings("""{"vision":{"enabled":true}}"""));

        (await refused.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("no layout analyser");
        described.Warnings.Should().ContainSingle(warning => warning.Code == ImageParser.OcrSkipped);
    }

    [Fact]
    public async Task A_format_the_decoder_cannot_read__is_kept_for_vision_without_a_size()
    {
        var document = await Media.ParseAsync(new ImageParser([new ReadingAnalyzer("x")], _blobs), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "svg", Media.Settings("""{"vision":{"enabled":true}}"""));

        document.Images.Single().Should().Match<ImageAsset>(image => image.MediaType == "image/svg+xml" && image.Width == 0);
        document.Warnings.Should().ContainSingle(warning => warning.Code == ImageParser.OcrSkipped);
    }

    [Fact]
    public async Task Bytes_that_are_not_an_image__are_refused()
    {
        var act = () => Media.ParseAsync(new ImageParser([new ReadingAnalyzer()], _blobs), "not an image"u8.ToArray(), "png");

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public void Text__falls_back_to_the_lines_when_no_region_has_text() =>
        ImageParser.Text(new PageLayout(0, []) { Lines = [new LayoutLine(new BoundingBox(0, 0, 1, 1), " one ", 1), new LayoutLine(new BoundingBox(0, 2, 1, 3), "two", 1)] }).Should().Be("one\ntwo");

    [Fact]
    public void Descriptor__runs_in_the_parser_host_and_reads_the_image_formats()
    {
        var parser = new ImageParser([], _blobs);

        parser.Descriptor.Isolation.Should().Be(IsolationMode.ParserHost);
        parser.CanParse(new SourceFileInfo("a.webp", "webp", 10), new ParserOptions()).Should().BeTrue();
        parser.CanParse(new SourceFileInfo("a.pdf", "pdf", 10), new ParserOptions()).Should().BeFalse();
    }
}

/// <summary>A speech-to-text model that answers each recording with what the test scripts, and remembers the recordings.</summary>
internal sealed class ScriptedSpeech(Func<int, byte[], Transcript> answer) : ISpeechToText, IParserModels
{
    public List<byte[]> Recordings { get; } = [];

    public string? Model { get; private set; }

    public Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken cancellationToken)
    {
        Model = model;
        return Task.FromResult<ISpeechToText>(this);
    }

    public Task<Microsoft.Extensions.AI.IChatClient> GetVisionChatClientAsync(string? model, CancellationToken cancellationToken) => throw new NotSupportedException();

    public async Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var copy = new MemoryStream();
        await audio.CopyToAsync(copy, cancellationToken);
        Recordings.Add(copy.ToArray());
        return answer(Recordings.Count - 1, copy.ToArray());
    }
}

[Trait("Category", "Unit")]
public sealed class AudioParserTests
{
    [Fact]
    public async Task Segments__carry_their_start_and_end_times()
    {
        var speech = new ScriptedSpeech((_, _) => new Transcript("Hello there. Goodbye.", "en", TimeSpan.FromSeconds(4), [new(TimeSpan.Zero, TimeSpan.FromSeconds(2), "Hello there.", "A"), new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), "Goodbye.")]));

        var document = await Media.ParseAsync(new AudioParser(), Media.Wave(4), "wav", Media.Settings("""{"speechModel":"whisper@main@openai"}"""), speech);

        document.Blocks.OfType<MediaSegmentBlock>().Select(block => (block.Start, block.End, block.Speaker, block.Text))
            .Should().Equal((TimeSpan.Zero, TimeSpan.FromSeconds(2), "A", "Hello there."), (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), (string?)null, "Goodbye."));
        document.Info.Language.Should().Be("en");
        speech.Model.Should().Be("whisper@main@openai");
    }

    [Fact]
    public void A_long_recording__is_cut_in_its_quiet_moments()
    {
        // Ten seconds in pieces of at most four, looking two seconds back: quiet from 3.2 to 3.4 s and from 6.5 to 6.7 s.
        var pieces = WaveSplit(10, 4, (3.2, 3.4), (6.5, 6.7));

        pieces.Select(piece => Math.Round(piece.Start.TotalSeconds, 1)).Should().Equal(0, 3.2, 6.5);
        pieces.Sum(piece => piece.Duration.TotalSeconds).Should().BeApproximately(10, 0.001);
        WaveAudio.Read(pieces[1].Encode()).Duration.TotalSeconds.Should().BeApproximately(3.3, 0.001, "each piece is a WAV of its own");
    }

    [Fact]
    public void A_recording_within_the_limit__is_one_piece() => WaveSplit(3, 4).Should().ContainSingle();

    [Fact]
    public async Task The_times_of_each_piece__start_where_the_piece_does()
    {
        var speech = new ScriptedSpeech((index, _) => new Transcript($"piece {index}", Segments: [new(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), $"piece {index}")]));

        var document = await Media.ParseAsync(new AudioParser(), Media.Wave(70, (35, 36)), "wav", Media.Settings("""{"maximumSegmentSeconds":40}"""), speech);

        speech.Recordings.Should().HaveCount(2);
        document.Blocks.OfType<MediaSegmentBlock>().Select(block => (Math.Round(block.Start.TotalSeconds, 1), block.Text)).Should().Equal((0.5, "piece 0"), (35.5, "piece 1"));
    }

    [Fact]
    public async Task A_model_without_times__gives_one_segment_for_what_it_heard()
    {
        var speech = new ScriptedSpeech((_, _) => new Transcript("All of it at once."));

        var document = await Media.ParseAsync(new AudioParser(), Media.Wave(3), "wav", models: speech);

        var segment = document.Blocks.Should().ContainSingle().Which.Should().BeOfType<MediaSegmentBlock>().Subject;
        (segment.Start, segment.End, segment.Text).Should().Be((TimeSpan.Zero, TimeSpan.FromSeconds(3), "All of it at once."));
    }

    [Fact]
    public async Task Another_format__is_sent_whole_with_its_media_type()
    {
        var speech = new ScriptedSpeech((_, bytes) => new Transcript(bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var document = await Media.ParseAsync(new AudioParser(), [1, 2, 3, 4], "mp3", models: speech);

        document.Blocks.OfType<MediaSegmentBlock>().Single().Text.Should().Be("4");
    }

    [Fact]
    public async Task Without_models__the_parser_cannot_transcribe()
    {
        var act = () => Media.ParseAsync(new AudioParser(), Media.Wave(1), "wav");

        (await act.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("speech-to-text");
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 })]
    public async Task A_wav_that_is_not_one__is_refused(byte[] content)
    {
        var act = () => Media.ParseAsync(new AudioParser(), content, "wav", models: new ScriptedSpeech((_, _) => new Transcript(string.Empty)));

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    private static IReadOnlyList<WavePiece> WaveSplit(double seconds, double limit, params (double From, double To)[] quiet) =>
        WaveAudio.Read(Media.Wave(seconds, quiet)).Split(TimeSpan.FromSeconds(limit), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100));
}

[Trait("Category", "Unit")]
public sealed class ImageThumbnailRendererTests
{
    [Fact]
    public async Task A_large_image__is_made_small_enough_to_fit_and_keeps_its_shape()
    {
        using var content = new MemoryStream(Media.Png(1000, 500));

        var thumbnail = await new ImageThumbnailRenderer().RenderAsync(new ThumbnailRequest(new SourceFileInfo("a.png", "png", content.Length), content, 256), TestContext.Current.CancellationToken);

        (thumbnail!.Width, thumbnail.Height, thumbnail.MediaType).Should().Be((256, 128, "image/png"));
        SKBitmap.DecodeBounds(thumbnail.Data.ToArray()).Width.Should().Be(256);
    }

    [Fact]
    public async Task A_small_image__keeps_its_size()
    {
        using var content = new MemoryStream(Media.Png(40, 20));

        var thumbnail = await new ImageThumbnailRenderer().RenderAsync(new ThumbnailRequest(new SourceFileInfo("a.png", "png", content.Length), content), TestContext.Current.CancellationToken);

        (thumbnail!.Width, thumbnail.Height).Should().Be((40, 20));
    }

    [Fact]
    public async Task Bytes_that_are_not_an_image__are_refused()
    {
        using var content = new MemoryStream([1, 2, 3]);

        var act = () => new ImageThumbnailRenderer().RenderAsync(new ThumbnailRequest(new SourceFileInfo("a.png", "png", 3), content), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>();
    }
}
