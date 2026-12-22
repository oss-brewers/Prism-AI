using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Component")]
public sealed class OutOfProcessPageRendererTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("prismrag-oop-pages-").FullName;
    private readonly FakeTimeProvider _time = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (OutOfProcessPageRenderer Renderer, ParserHostPool Pool) Create(Func<RenderPagesMessage, Task<ParserHostMessage>> answer)
    {
        var options = new ParserHostOptions { TemporaryDirectory = _root };
        var pool = new ParserHostPool(new FakeChildFactory((request, _, _) => answer((RenderPagesMessage)request)), options, NullLogger<ParserHostPool>.Instance);
        return (new OutOfProcessPageRenderer(new IsolatedPages(), pool, new PoisonInputTracker(_time, options), options), pool);
    }

    private static PageRenderRequest Request() => new(new SourceFileInfo("a.pdf", "pdf", 4, "application/pdf"), new MemoryStream("%PDF"u8.ToArray()), [0, 2], 120);

    // As a parser host does: an image per page asked for and the list of them.
    private static async Task<ParserHostMessage> WriteAsync(RenderPagesMessage message, string? list = null)
    {
        var pages = new List<RenderedPage>();
        foreach (var index in message.PageIndexes)
        {
            var file = $"page-{index}.png";
            await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, file), [(byte)index]);
            pages.Add(new RenderedPage(index, file, "image/png", 8, 9, message.Dpi));
        }

        await File.WriteAllTextAsync(Path.Combine(message.OutputDirectory, "pages.json"), list ?? JsonSerializer.Serialize(pages, ParserHostProtocol.SerializerOptions));
        return new ResultMessage { Id = message.Id, ResultFile = "pages.json" };
    }

    [Fact]
    public async Task The_pages__are_read_from_the_folder_the_process_wrote_and_the_folder_removed()
    {
        RenderPagesMessage? sent = null;
        var (renderer, pool) = Create(message =>
        {
            sent = message;
            return WriteAsync(message);
        });
        await using var pooled = pool;

        var pages = await renderer.RenderAsync(Request(), TestContext.Current.CancellationToken);

        pages.Select(page => (page.PageIndex, page.Data.ToArray()[0], page.Width, page.Dpi)).Should().Equal((0, (byte)0, 8, 120), (2, (byte)2, 8, 120));
        (sent!.RendererId, sent.Dpi).Should().Be(("test.pages", 120));
        sent.PageIndexes.Should().Equal(0, 2);
        renderer.Descriptor.Id.Should().Be("test.pages");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task A_result_without_a_list__has_no_pages_and_a_list_that_cannot_be_read__is_refused()
    {
        var (empty, emptyPool) = Create(message => Task.FromResult<ParserHostMessage>(new ResultMessage { Id = message.Id }));
        await using var first = emptyPool;
        var (broken, brokenPool) = Create(message => WriteAsync(message, "{ not json"));
        await using var second = brokenPool;

        (await empty.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().BeEmpty();
        await FluentActions.Awaiting(() => broken.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*cannot be read*");
    }

    [Fact]
    public async Task A_process_failure__is_transient_then_permanent_and_a_reported_failure_keeps_its_kind()
    {
        var (crashing, pool) = Create(_ => throw new ParserHostFaultException(ParserHostFaultReason.Crashed, "exited", "native failure"));
        await using var pooled = pool;
        var (refusing, otherPool) = Create(message => Task.FromResult<ParserHostMessage>(new ErrorMessage(ParserHostErrorKind.Transient, "busy") { Id = message.Id }));
        await using var otherPooled = otherPool;

        await FluentActions.Awaiting(() => crashing.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<TransientPortException>();
        await FluentActions.Awaiting(() => crashing.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*twice*");
        await FluentActions.Awaiting(() => refusing.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<TransientPortException>().WithMessage("busy");
    }

    private sealed class IsolatedPages : IPageRenderer
    {
        public PageRendererDescriptor Descriptor { get; } = new() { Id = "test.pages", Formats = ["pdf"], Isolation = IsolationMode.ParserHost };

        public Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Runs in the parser host.");
    }
}
