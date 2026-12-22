using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Plugins.Parsing.Media;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using PrismRag.Testing.Plugins;
using SkiaSharp;

namespace PrismRag.Ingestion.Tests;

internal static class Images
{
    public static byte[] Png(int width = 8, int height = 8, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color ?? SKColors.Red);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    public static async Task<ImageAsset> StoreAsync(IBlobStore blobs, WorkspaceId workspace, DocumentId document, string id, byte[] bytes)
    {
        var key = BlobKey.DocumentImage(workspace, document, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), "png");
        using var content = new MemoryStream(bytes);
        await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = "image/png" }, TestContext.Current.CancellationToken);
        return new ImageAsset(id, key, "image/png", 8, 8);
    }

    public static ParsedDocument Document(IReadOnlyList<ImageAsset> images, params Block[] blocks) => new()
    {
        Info = new DocumentInfo { SourceFormat = "pdf", ParserId = "test" },
        Blocks = [.. blocks.Select((block, order) => block with { Order = order })],
        Images = images,
    };
}

[Trait("Category", "Component")]
public sealed class ImageAssetStoreTests
{
    private readonly InMemoryBlobStore _blobs = new();
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();

    [Fact]
    public async Task Identical_images__are_stored_once_and_their_figures_point_at_the_one_kept()
    {
        var first = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png());
        var second = await Images.StoreAsync(_blobs, _workspace, _document, "img-2", Images.Png());
        var parsed = Images.Document([first, second], new FigureBlock("img-1") { Order = 0 }, new FigureBlock("img-2") { Order = 0 });

        var result = await new ImageAssetStore(_blobs, new ImageLimits()).ApplyAsync(parsed, TestContext.Current.CancellationToken);

        result.Images.Should().ContainSingle().Which.Id.Should().Be("img-1");
        result.Blocks.OfType<FigureBlock>().Select(figure => figure.ImageId).Should().Equal("img-1", "img-1");
        result.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task An_image_over_the_size_limit__is_skipped_and_its_figure_kept_as_its_text()
    {
        var small = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png(2, 2));
        var large = await Images.StoreAsync(_blobs, _workspace, _document, "img-2", Images.Png(400, 400, SKColors.Blue));
        var limit = (await _blobs.HeadAsync(small.Key, TestContext.Current.CancellationToken))!.Length;
        var parsed = Images.Document([small, large], new FigureBlock("img-1") { Order = 0 }, new FigureBlock("img-2", Caption: "Figure 2: the plant") { Order = 0 }, new ParagraphBlock("After") { Order = 0 });

        var result = await new ImageAssetStore(_blobs, new ImageLimits { MaximumImageBytes = limit }).ApplyAsync(parsed, TestContext.Current.CancellationToken);

        result.Images.Select(image => image.Id).Should().Equal("img-1");
        result.Blocks.Select(block => block.GetType().Name).Should().Equal(nameof(FigureBlock), nameof(ParagraphBlock), nameof(ParagraphBlock));
        result.Blocks.OfType<ParagraphBlock>().First().Text.Should().Be("Figure 2: the plant");
        result.Blocks.Select(block => block.Order).Should().Equal(0, 1, 2);
        (await _blobs.HeadAsync(large.Key, TestContext.Current.CancellationToken)).Should().BeNull("a skipped image is not kept");
        result.Warnings.Should().ContainSingle().Which.Message.Should().Contain("1 of 2 images were skipped").And.Contain($"1 larger than {limit} bytes");
    }

    [Fact]
    public async Task A_run_beyond_its_image_count__skips_the_excess_with_a_warning_of_the_counts()
    {
        var images = new List<ImageAsset>();
        for (var index = 0; index < 5; index++)
        {
            images.Add(await Images.StoreAsync(_blobs, _workspace, _document, $"img-{index + 1}", Images.Png(2 + index, 2)));
        }

        var parsed = Images.Document(images, [.. images.Select(image => (Block)new FigureBlock(image.Id) { Order = 0 })]);

        var result = await new ImageAssetStore(_blobs, new ImageLimits { MaximumImages = 3 }).ApplyAsync(parsed, TestContext.Current.CancellationToken);

        result.Images.Should().HaveCount(3);
        result.Blocks.Should().HaveCount(3, "a figure without an image or text goes");
        result.Warnings.Should().ContainSingle(warning => warning.Code == ImageAssetStore.ImagesSkipped).Which.Message.Should().Contain("2 of 5 images were skipped: 2 beyond 3 images");
    }

    [Fact]
    public async Task A_run_beyond_its_bytes__skips_the_images_past_the_total()
    {
        var first = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png(3, 3));
        var second = await Images.StoreAsync(_blobs, _workspace, _document, "img-2", Images.Png(4, 4));
        var total = (await _blobs.HeadAsync(first.Key, TestContext.Current.CancellationToken))!.Length;

        var result = await new ImageAssetStore(_blobs, new ImageLimits { MaximumRunBytes = total }).ApplyAsync(Images.Document([first, second], new FigureBlock("img-1") { Order = 0 }, new FigureBlock("img-2", OcrText: "kept as text") { Order = 0 }), TestContext.Current.CancellationToken);

        result.Images.Select(image => image.Id).Should().Equal("img-1");
        result.Warnings.Single().Message.Should().Contain("beyond").And.Contain("bytes in all");
    }

    [Fact]
    public async Task A_duplicate_of_a_skipped_image__is_skipped_with_it()
    {
        var first = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png(300, 300, SKColors.Green));
        var second = first with { Id = "img-2" };
        var parsed = Images.Document([first, second], new FigureBlock("img-1") { Order = 0 }, new FigureBlock("img-2", Caption: "again") { Order = 0 });

        var result = await new ImageAssetStore(_blobs, new ImageLimits { MaximumImageBytes = 10 }).ApplyAsync(parsed, TestContext.Current.CancellationToken);

        result.Images.Should().BeEmpty();
        result.Blocks.Should().ContainSingle().Which.Should().BeOfType<ParagraphBlock>().Which.Text.Should().Be("again");
    }

    [Fact]
    public async Task A_document_without_images__is_left_as_it_is()
    {
        var parsed = Images.Document([], new ParagraphBlock("Text") { Order = 0 });

        (await new ImageAssetStore(_blobs, new ImageLimits()).ApplyAsync(parsed, TestContext.Current.CancellationToken)).Should().BeSameAs(parsed);
    }
}

[Trait("Category", "Component")]
public sealed class VisionEnhancementStepTests
{
    private readonly InMemoryBlobStore _blobs = new();
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();
    private readonly FakeModels _models = new();

    private static VisionOptions Settings(string json) => VisionOptions.From(JsonDocument.Parse(json).RootElement);

    [Fact]
    public async Task A_description__is_attached_to_each_figure_from_its_image()
    {
        var chat = new ScriptedChatClient().Reply("A red square.");
        _models.Chat = chat;
        var image = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png());

        var result = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([image], new FigureBlock("img-1", Caption: "Figure 1") { Order = 0 }), Settings("""{"vision":{"enabled":true}}"""), _workspace, _document, TestContext.Current.CancellationToken);

        result.Blocks.OfType<FigureBlock>().Single().Description.Should().Be("A red square.");
        var request = chat.Requests.Single().Messages.Single();
        request.Contents.OfType<DataContent>().Single().MediaType.Should().Be("image/png");
        request.Text.Should().Contain("Describe this image");
        _models.Uses.Single().Should().Match<ModelUse>(use => use.Feature == VisionEnhancementStep.Feature && use.Requires == ModelCapabilities.Vision && use.Lane == ModelLane.Background);
    }

    [Fact]
    public async Task Tables__are_described_when_the_option_is_on_and_not_otherwise()
    {
        var table = new TableBlock("<table><tr><th>Year</th></tr><tr><td>2026</td></tr></table>", []) { Order = 0 };
        _models.Chat = new ScriptedChatClient().Reply("A table of one year.");

        var without = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([], table), Settings("""{"vision":{"enabled":true}}"""), _workspace, _document, TestContext.Current.CancellationToken);
        var with = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([], table), Settings("""{"vision":{"enabled":true,"tables":true,"model":"gpt-4o@main@openai"}}"""), _workspace, _document, TestContext.Current.CancellationToken);

        without.Blocks.OfType<TableBlock>().Single().Description.Should().BeNull();
        with.Blocks.OfType<TableBlock>().Single().Description.Should().Be("A table of one year.");
    }

    [Fact]
    public async Task A_second_run__takes_the_description_from_the_cache_without_calling_the_model()
    {
        var chat = new ScriptedChatClient().Reply("Once only.");
        _models.Chat = chat;
        var image = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png());
        var parsed = Images.Document([image], new FigureBlock("img-1") { Order = 0 });
        var settings = Settings("""{"vision":{"enabled":true,"prompt":"Say what it is."}}""");

        await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(parsed, settings, _workspace, _document, TestContext.Current.CancellationToken);
        var again = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(parsed, settings, _workspace, _document, TestContext.Current.CancellationToken);

        again.Blocks.OfType<FigureBlock>().Single().Description.Should().Be("Once only.");
        chat.Requests.Should().ContainSingle("the second run reads the cache");
        chat.Requests[0].Messages[0].Text.Should().Contain("Say what it is.");
    }

    [Fact]
    public async Task A_model_failure__keeps_the_block_and_warns_once()
    {
        _models.Chat = new ScriptedChatClient().Throw(new InvalidOperationException("The model is overloaded."));
        var image = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png());

        var result = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([image], new FigureBlock("img-1", Caption: "kept") { Order = 0 }), Settings("""{"vision":{"enabled":true}}"""), _workspace, _document, TestContext.Current.CancellationToken);

        result.Blocks.OfType<FigureBlock>().Single().Should().Match<FigureBlock>(figure => figure.Caption == "kept" && figure.Description == null);
        result.Warnings.Should().ContainSingle(warning => warning.Code == VisionEnhancementStep.VisionFailed).Which.Message.Should().Contain("overloaded");
    }

    [Fact]
    public async Task An_empty_description__counts_as_a_failure()
    {
        _models.Chat = new ScriptedChatClient().Reply("   ");
        var image = await Images.StoreAsync(_blobs, _workspace, _document, "img-1", Images.Png());

        var result = await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([image], new FigureBlock("img-1") { Order = 0 }), Settings("""{"vision":{"enabled":true}}"""), _workspace, _document, TestContext.Current.CancellationToken);

        result.Warnings.Single().Message.Should().Contain("empty description");
    }

    [Fact]
    public async Task When_off__nothing_is_asked()
    {
        var parsed = Images.Document([], new FigureBlock("img-1") { Order = 0 });

        (await new VisionEnhancementStep(_models, _blobs).EnhanceAsync(parsed, VisionOptions.Off, _workspace, _document, TestContext.Current.CancellationToken)).Should().BeSameAs(parsed);
        _models.Uses.Should().BeEmpty();
    }

    [Fact]
    public async Task A_model_that_is_not_a_reference__is_refused()
    {
        var act = () => new VisionEnhancementStep(_models, _blobs).EnhanceAsync(Images.Document([], new FigureBlock("img-1") { Order = 0 }), Settings("""{"vision":{"enabled":true,"model":"gpt-4o"}}"""), _workspace, _document, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public void Settings__are_off_unless_vision_is_enabled() =>
        new[] { "{}", """{"vision":"on"}""", """{"vision":{"enabled":false}}""" }.Select(json => Settings(json).Enabled).Should().OnlyContain(enabled => !enabled);
}

[Trait("Category", "Unit")]
public sealed class IngestionParserModelsTests
{
    [Fact]
    public async Task A_named_model__is_resolved_on_the_background_lane()
    {
        var models = new FakeModels { Speech = new ScriptedSpeechToText() };
        var document = DocumentId.New();

        var speech = await new IngestionParserModels(models, document).GetSpeechToTextAsync("whisper@main@openai", TestContext.Current.CancellationToken);

        speech.Should().BeSameAs(models.Speech);
        models.Uses.Single().Should().Be(new ModelUse(IngestionParserModels.TranscriptionFeature, document.ToString()) { Lane = ModelLane.Background });
    }

    [Fact]
    public async Task A_vision_model__is_resolved_as_needing_vision_on_the_background_lane()
    {
        var models = new FakeModels { Chat = new ScriptedChatClient() };
        var document = DocumentId.New();

        var chat = await new IngestionParserModels(models, document).GetVisionChatClientAsync(null, TestContext.Current.CancellationToken);
        var failing = () => new IngestionParserModels(new FakeModels(), document).GetVisionChatClientAsync("gpt-4o@main@openai", TestContext.Current.CancellationToken);

        chat.Should().BeSameAs(models.Chat);
        models.Uses.Single().Should().Be(new ModelUse(IngestionParserModels.VisionParsingFeature, document.ToString()) { Requires = ModelCapabilities.Vision, Lane = ModelLane.Background });
        await failing.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task The_pages_of_the_file__are_rendered_from_its_temporary_copy_each_time()
    {
        var path = Path.Combine(Path.GetTempPath(), "prismrag-pages-" + Guid.CreateVersion7().ToString("N") + ".pdf");
        await File.WriteAllBytesAsync(path, await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report.pdf"), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        try
        {
            var pages = new IngestionPageImages(new PdfPageImageRenderer(), new SourceFileInfo("report.pdf", "pdf", new FileInfo(path).Length), path);

            (await pages.RenderAsync([0], 72, TestContext.Current.CancellationToken)).Single().PageIndex.Should().Be(0);
            (await pages.RenderAsync([1], 72, TestContext.Current.CancellationToken)).Single().PageIndex.Should().Be(1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("whisper")]
    [InlineData(null)]
    public async Task A_bad_reference_or_no_model__fails_the_parse_as_permanent(string? model)
    {
        var act = () => new IngestionParserModels(new FakeModels(), DocumentId.New()).GetSpeechToTextAsync(model, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>();
    }
}

[Trait("Category", "Component")]
public sealed class ThumbnailGeneratorTests
{
    private readonly InMemoryBlobStore _blobs = new();
    private readonly FakeDocuments _documents = new();
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    [Fact]
    public async Task A_pdf__gets_its_first_page_as_its_thumbnail()
    {
        var document = await AddAsync("report.pdf", "application/pdf", await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report.pdf"), TestContext.Current.CancellationToken));

        var outcome = await RunAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        var key = BlobKey.Parse(_documents.Thumbnails[document]);
        var bitmap = SKBitmap.DecodeBounds(await ReadAsync(key));
        Math.Max(bitmap.Width, bitmap.Height).Should().Be(ThumbnailGenerator.MaximumEdge);
        BlobPrefix.ForDocument(_workspace, document).Contains(key).Should().BeTrue();
    }

    [Fact]
    public async Task An_image__gets_itself_made_small()
    {
        var document = await AddAsync("photo.png", "image/png", Images.Png(512, 256));

        await RunAsync(document);

        SKBitmap.DecodeBounds(await ReadAsync(BlobKey.Parse(_documents.Thumbnails[document]))).Should().Match<SKImageInfo>(info => info.Width == 256 && info.Height == 128);
    }

    [Fact]
    public async Task A_format_without_a_renderer__keeps_the_placeholder()
    {
        var document = await AddAsync("notes.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [1, 2, 3]);

        (await RunAsync(document)).Should().Be(JobOutcome.Completed);
        _documents.Thumbnails.Should().NotContainKey(document);
    }

    [Fact]
    public async Task A_file_the_renderer_cannot_read__keeps_the_placeholder()
    {
        var document = await AddAsync("broken.png", "image/png", [1, 2, 3]);

        (await RunAsync(document)).Should().Be(JobOutcome.Completed);
        _documents.Thumbnails.Should().NotContainKey(document);
    }

    [Fact]
    public async Task A_renderer_that_may_pass__is_tried_again_and_one_with_nothing_to_show__keeps_the_placeholder()
    {
        var document = await AddAsync("page.pdf", "application/pdf", [1, 2, 3]);

        var retried = await RunAsync(document, new Answering(new TransientPortException("The parser host is busy.")));
        var empty = await RunAsync(document, new Answering(null));

        retried.Should().BeOfType<RetryJobOutcome>();
        empty.Should().Be(JobOutcome.Completed);
        _documents.Thumbnails.Should().NotContainKey(document);
    }

    [Fact]
    public async Task A_document_that_is_gone__is_done_with()
    {
        (await RunAsync(DocumentId.New())).Should().Be(JobOutcome.Completed);
    }

    [Fact]
    public void The_job__names_its_document_and_goes_to_the_ingestion_queue()
    {
        var document = DocumentId.New();

        var envelope = ThumbnailJob.Envelope(_workspace, document, new IdFactory(TimeProvider.System));

        envelope.Queue.Should().Be(IngestionJob.Queue);
        ThumbnailJob.FromEnvelope(envelope).Should().Be(new ThumbnailJob(_workspace, document));
    }

    private async Task<DocumentId> AddAsync(string name, string mediaType, byte[] content)
    {
        var key = BlobKey.ContentAddressed(_workspace, PrismRag.SharedKernel.ContentHash.OfBytes(content));
        using (var stream = new MemoryStream(content))
        {
            await _blobs.PutAsync(key, stream, null, TestContext.Current.CancellationToken);
        }

        var document = new IngestibleDocument(DocumentId.New(), DatasetId.New(), name, mediaType, content.Length, new string('a', 64), "pending", 0, Modes.General(), "embed@main@scripted", key.ToString());
        return _documents.Add(document).Id;
    }

    private async Task<JobOutcome> RunAsync(DocumentId document, IThumbnailRenderer? renderer = null)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        IThumbnailRenderer[] renderers = renderer is null ? [new PdfThumbnailRenderer(), new ImageThumbnailRenderer()] : [renderer];
        var generator = new ThumbnailGenerator(_documents, _blobs, renderers, services, NullLogger<ThumbnailGenerator>.Instance);
        var job = new ThumbnailJob(_workspace, document);
        return await generator.HandleAsync(job, new JobContext(ThumbnailJob.Envelope(_workspace, document, new IdFactory(TimeProvider.System)), 1, 3), TestContext.Current.CancellationToken);
    }

    // A renderer of PDF that fails as it is told, or has nothing to show.
    private sealed class Answering(Exception? failure) : IThumbnailRenderer
    {
        public ThumbnailRendererDescriptor Descriptor { get; } = new() { Id = "answering", Formats = ["pdf"] };

        public Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken) =>
            failure is null ? Task.FromResult<Thumbnail?>(null) : Task.FromException<Thumbnail?>(failure);
    }

    private async Task<byte[]> ReadAsync(BlobKey key)
    {
        await using var stream = await _blobs.OpenReadAsync(key, null, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }
}

[Trait("Category", "Component")]
public sealed class ThumbnailOnUploadTests
{
    [Fact]
    public async Task An_upload__queues_a_thumbnail_job_per_document_from_the_host_container()
    {
        await using var host = await IngestionApiHost.StartAsync();
        await using var scope = host.Host.App.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ThumbnailOnUpload>();
        var workspace = WorkspaceId.Parse(host.Team);

        var result = await handler.HandleAsync(new DocumentsUploaded(workspace, DatasetId.Parse(host.Dataset), [DocumentId.New(), DocumentId.New()], AutoParse: false), null!, TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
    }
}
