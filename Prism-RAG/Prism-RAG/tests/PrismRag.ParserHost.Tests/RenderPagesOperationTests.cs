using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.ParserHost.Tests;

/// <summary>A page renderer that answers a small image for each page asked for, of the size the test gives.</summary>
internal sealed class SizedPages(int width, int height) : IPageRenderer
{
    public PageRendererDescriptor Descriptor { get; } = new() { Id = "test.pages", Formats = ["pdf"], Isolation = IsolationMode.ParserHost };

    public Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PageImage>>([.. request.PageIndexes.Select(index => new PageImage(index, new byte[] { (byte)index, 1, 2 }, "image/png", width, height, request.Dpi))]);
}

[Trait("Category", "Unit")]
public sealed class RenderPagesOperationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-render-op-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private RenderPagesMessage Message(string id, string renderer = "test.pages", params int[] pages)
    {
        var source = Path.Combine(_folder, $"{id}.pdf");
        File.WriteAllBytes(source, [1, 2, 3]);
        return new RenderPagesMessage { Id = id, RendererId = renderer, File = new ParserHostFile("a.pdf", "pdf", 3), SourcePath = source, OutputDirectory = Path.Combine(_folder, "out-" + id), PageIndexes = pages, Dpi = 96 };
    }

    [Fact]
    public async Task The_pages__are_written_with_their_list_within_the_page_limit()
    {
        await using var session = await LoopSession.StartAsync(limits: new ParserHostOptions { MaximumPages = 2 }, pages: [new SizedPages(10, 20)]);
        var message = Message("pages", "test.pages", 0, 1, 5);

        await session.SendAsync(message);
        var result = (ResultMessage)(await session.ReplyAsync()).Reply;

        var pages = JsonSerializer.Deserialize<List<RenderedPage>>(await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, result.ResultFile!), TestContext.Current.CancellationToken), ParserHostProtocol.SerializerOptions)!;
        pages.Select(page => (page.PageIndex, page.Width, page.Height, page.Dpi)).Should().Equal((0, 10, 20, 96), (1, 10, 20, 96));
        (await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, pages[1].File), TestContext.Current.CancellationToken)).Should().Equal(1, 1, 2);
    }

    [Fact]
    public async Task A_page_over_the_pixel_limit_an_unknown_renderer_or_a_missing_source__is_refused()
    {
        await using var session = await LoopSession.StartAsync(limits: new ParserHostOptions { MaximumPixelsPerPage = 100 }, pages: [new SizedPages(20, 20)]);

        await session.SendAsync(Message("big", "test.pages", 0));
        var big = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(Message("unknown", "no.such", 0));
        var unknown = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(Message("missing", "test.pages", 0) with { SourcePath = Path.Combine(_folder, "absent.pdf") });
        var missing = (ErrorMessage)(await session.ReplyAsync()).Reply;

        big.Message.Should().Contain("pixels");
        unknown.Message.Should().Contain("no.such");
        missing.Message.Should().Contain("does not exist");
    }

    [Fact]
    public async Task A_host_without_page_renderers__refuses_the_operation()
    {
        await using var session = await LoopSession.StartAsync();

        await session.SendAsync(Message("none", "test.pages", 0));

        ((ErrorMessage)(await session.ReplyAsync()).Reply).Kind.Should().Be(ParserHostErrorKind.Permanent);
    }
}
