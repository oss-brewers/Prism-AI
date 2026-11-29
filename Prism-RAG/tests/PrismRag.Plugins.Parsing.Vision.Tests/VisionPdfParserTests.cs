using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Conformance;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Vision.Tests;

/// <summary>The pages of a file rendered in this process, as the parser stage renders them in the parser host.</summary>
internal sealed class RenderedPages(byte[] pdf) : IPageImages
{
    public List<IReadOnlyList<int>> Asked { get; } = [];

    public async Task<IReadOnlyList<PageImage>> RenderAsync(IReadOnlyList<int> pageIndexes, int dpi, CancellationToken cancellationToken)
    {
        lock (Asked)
        {
            Asked.Add(pageIndexes);
        }

        using var content = new MemoryStream(pdf);
        return await new PdfPageImageRenderer().RenderAsync(new PageRenderRequest(new SourceFileInfo("file.pdf", "pdf", pdf.Length), content, pageIndexes, dpi), cancellationToken);
    }
}

/// <summary>A vision model that answers each page with the Markdown the test gives for the page's place in the request, counted from one.</summary>
internal sealed class ScriptedVision(Func<int, string> answer) : IChatClient, IParserModels
{
    private int _calls;

    public string? Model { get; private set; }

    public List<string> Prompts { get; } = [];

    public int Calls => Volatile.Read(ref _calls);

    public Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IChatClient> GetVisionChatClientAsync(string? model, CancellationToken cancellationToken)
    {
        Model = model;
        return Task.FromResult<IChatClient>(this);
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var message = messages.Single();
        var image = message.Contents.OfType<DataContent>().Single();
        image.MediaType.Should().Be("image/png");
        lock (Prompts)
        {
            Prompts.Add(message.Text);
        }

        // The page is told by the size of its image, which the tests do not depend on: the answer is by call.
        var call = Interlocked.Increment(ref _calls);
        var text = answer(call);
        return text == "THROW" ? throw new InvalidOperationException("The model is overloaded.") : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

internal static class Pages
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Vision.Tests/Fixtures";

    // One page at a time keeps the order of the calls the order of the pages, so that the answers are the same each run.
    public static ParserOptions Serial { get; } = new() { Settings = JsonDocument.Parse("""{"concurrency":1}""").RootElement };

    public static async Task<(ParsedDocument Document, ScriptedVision Model, RenderedPages Pages)> ParseAsync(string fixture, Func<int, string> answer, ParserOptions? options = null)
    {
        var pdf = await File.ReadAllBytesAsync(SolutionRoot.Combine($"{Root}/{fixture}"), TestContext.Current.CancellationToken);
        var model = new ScriptedVision(answer);
        var pages = new RenderedPages(pdf);
        using var content = new MemoryStream(pdf);
        var document = await new VisionPdfParser().ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo(fixture, "pdf", pdf.Length), Content = content, Options = options ?? Serial, Models = model, Pages = pages },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
        return (document, model, pages);
    }
}

public sealed class VisionPdfFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new VisionPdfParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Pages.Root, "*.pdf", Pages.Serial);

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("pdf", "not a pdf"u8.ToArray())];

    // What the parser stage adds: a vision model, here one that answers each page with a heading and a paragraph, and the pages rendered.
    public override ParseRequest Prepare(ParseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var copy = new MemoryStream();
        request.Content.CopyTo(copy);
        var bytes = copy.ToArray();
        return request with
        {
            Content = new MemoryStream(bytes),
            Models = new ScriptedVision(page => $"# Page {page}\n\nThe text of page {page}."),
            Pages = new RenderedPages(bytes),
        };
    }
}

[Trait("Category", "Conformance")]
public sealed class VisionPdfParserConformance(VisionPdfFixture fixture) : DocumentParserConformanceTests<VisionPdfFixture>(fixture), IClassFixture<VisionPdfFixture>;

[Trait("Category", "Unit")]
public sealed class VisionPdfParserTests
{
    [Fact]
    public async Task Markdown__is_mapped_to_headings_lists_and_tables()
    {
        var (document, _, _) = await Pages.ParseAsync("letter.pdf", _ => "```markdown\n# Tariffs\n\n- Old price\n- New price\n\n| Month | Price |\n|---|---|\n| May | 12 |\n```");

        document.Blocks.Select(block => block.GetType().Name).Should().Equal(nameof(HeadingBlock), nameof(ListItemBlock), nameof(ListItemBlock), nameof(TableBlock));
        document.Blocks.OfType<TableBlock>().Single().Cells.Should().Contain(new TableCell(1, 1, "12"));
    }

    [Fact]
    public async Task Each_block__keeps_the_page_it_came_from()
    {
        var (document, model, pages) = await Pages.ParseAsync("chapters.pdf", page => $"# Chapter {page}\n\nText.");

        document.Info.PageCount.Should().Be(5);
        document.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Text, heading.Position!.PageIndex)).Should().Equal(("Chapter 1", 0), ("Chapter 2", 1), ("Chapter 3", 2), ("Chapter 4", 3), ("Chapter 5", 4));
        document.Blocks.Should().OnlyContain(block => block.Position!.Box.Right > 500, "a block is placed on the whole of its page");
        model.Calls.Should().Be(5);
        pages.Asked.SelectMany(batch => batch).Should().Equal(0, 1, 2, 3, 4);
    }

    [Fact]
    public async Task A_page_the_model_refuses_or_fails__is_skipped_with_a_warning_and_the_rest_read()
    {
        var (document, _, _) = await Pages.ParseAsync("chapters.pdf", page => page switch { 2 => "I'm sorry, I can't help with that.", 4 => "THROW", _ => $"# Chapter {page}" });

        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Equal("Chapter 1", "Chapter 3", "Chapter 5");
        document.Warnings.Select(warning => (warning.Code, warning.PageIndex)).Should().Equal((VisionPdfParser.PageSkipped, 1), (VisionPdfParser.PageSkipped, 3));
        document.Warnings[1].Message.Should().Contain("overloaded");
    }

    [Fact]
    public async Task The_model_and_prompt_settings__are_used_and_pages_go_in_parallel_within_the_bound()
    {
        var options = new ParserOptions { Settings = JsonDocument.Parse("""{"model":"gpt-4o@main@openai","prompt":"Read the page.","concurrency":2,"dpi":100}""").RootElement, MaximumPages = 3 };

        var (document, model, pages) = await Pages.ParseAsync("chapters.pdf", page => $"Paragraph {page}.", options);

        model.Model.Should().Be("gpt-4o@main@openai");
        model.Prompts.Should().OnlyContain(prompt => prompt == "Read the page.");
        pages.Asked.Should().OnlyContain(batch => batch.Count <= 2);
        document.Blocks.Should().HaveCount(3, "at most three pages are read");
    }

    [Fact]
    public async Task Without_models_or_pages__the_parser_cannot_read()
    {
        using var content = new MemoryStream([1]);
        var request = new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo("a.pdf", "pdf", 1), Content = content };

        await FluentActions.Awaiting(() => new VisionPdfParser().ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*vision model*");
        await FluentActions.Awaiting(() => new VisionPdfParser().ParseAsync(request with { Models = new ScriptedVision(_ => string.Empty) }, new Progress<StageProgress>(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*rendered pages*");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("I cannot read this image.", true)]
    [InlineData("# A heading", false)]
    public void A_refusal__is_told_from_a_transcription(string answer, bool refusal) => VisionPdfParser.IsRefusal(answer).Should().Be(refusal);

    [Fact]
    public void A_fence__is_taken_off_the_markdown() => VisionPdfParser.Unfence("```md\n# Title\n```").Should().Be("# Title");

    [Fact]
    public void Descriptor__needs_a_vision_model() => new VisionPdfParser().Descriptor.RequiredModels.Should().Be(ModelCapabilities.Vision);
}
