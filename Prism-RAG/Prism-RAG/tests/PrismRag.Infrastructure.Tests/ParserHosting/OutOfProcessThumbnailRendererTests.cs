using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Component")]
public sealed class OutOfProcessThumbnailRendererTests : IDisposable
{
    private static readonly byte[] _png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private readonly string _root = Directory.CreateTempSubdirectory("prismrag-oop-thumb-").FullName;
    private readonly FakeTimeProvider _time = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (OutOfProcessThumbnailRenderer Renderer, FakeChildFactory Factory, ParserHostPool Pool) Create(Func<ThumbnailMessage, Task<ParserHostMessage>> answer)
    {
        var options = new ParserHostOptions { TemporaryDirectory = _root };
        var factory = new FakeChildFactory((request, _, _) => answer((ThumbnailMessage)request));
        var pool = new ParserHostPool(factory, options, NullLogger<ParserHostPool>.Instance);
        return (new OutOfProcessThumbnailRenderer(new IsolatedRenderer(), pool, new PoisonInputTracker(_time, options), options), factory, pool);
    }

    private static ThumbnailRequest Request(string content = "%PDF") => new(new SourceFileInfo("report.pdf", "pdf", content.Length, "application/pdf"), new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), 128);

    // As a parser host does: the image and its description into the output folder.
    private static async Task<ParserHostMessage> WriteAsync(ThumbnailMessage message, string image = "thumbnail.bin")
    {
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, "thumbnail.bin"), _png);
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, "thumbnail.json"), JsonSerializer.SerializeToUtf8Bytes(new ThumbnailResult(image, "image/png", 96, 128), ParserHostProtocol.SerializerOptions));
        return new ResultMessage { Id = message.Id, ResultFile = "thumbnail.json" };
    }

    [Fact]
    public async Task The_thumbnail__is_read_from_the_folder_the_process_wrote_and_the_folder_removed()
    {
        ThumbnailMessage? sent = null;
        string? source = null;
        var (renderer, _, pool) = Create(async message =>
        {
            sent = message;
            source = await File.ReadAllTextAsync(message.SourcePath, TestContext.Current.CancellationToken);
            return await WriteAsync(message);
        });
        await using var pooled = pool;

        var thumbnail = await renderer.RenderAsync(Request(), TestContext.Current.CancellationToken);

        source.Should().Be("%PDF");
        thumbnail!.Data.ToArray().Should().Equal(_png);
        (thumbnail.MediaType, thumbnail.Width, thumbnail.Height).Should().Be(("image/png", 96, 128));
        (sent!.RendererId, sent.MaximumEdge, sent.File.Extension).Should().Be(("test.thumbnail", 128, "pdf"));
        renderer.Descriptor.Id.Should().Be("test.thumbnail");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task A_file_with_nothing_to_show__gives_no_thumbnail()
    {
        var (renderer, _, pool) = Create(message => Task.FromResult<ParserHostMessage>(new ResultMessage { Id = message.Id }));
        await using var pooled = pool;

        (await renderer.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task A_description_that_cannot_be_read_or_an_answer_that_is_not_a_result__is_refused()
    {
        var (unreadable, _, pool) = Create(async message =>
        {
            await File.WriteAllTextAsync(Path.Combine(message.OutputDirectory, "thumbnail.json"), "{ not json", TestContext.Current.CancellationToken);
            return new ResultMessage { Id = message.Id, ResultFile = "thumbnail.json" };
        });
        await using var pooled = pool;
        var (strange, _, otherPool) = Create(message => Task.FromResult<ParserHostMessage>(new PingMessage { Id = message.Id }));
        await using var otherPooled = otherPool;

        await FluentActions.Awaiting(() => unreadable.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*cannot be read*");
        await FluentActions.Awaiting(() => strange.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*not a result*");
    }

    [Fact]
    public async Task An_image_named_outside_the_folder__is_refused()
    {
        var (renderer, _, pool) = Create(message => WriteAsync(message, "../../escape.png"));
        await using var pooled = pool;

        var act = () => renderer.RenderAsync(Request(), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*not one it wrote*");
    }

    [Theory]
    [InlineData(ParserHostErrorKind.Transient, typeof(TransientPortException))]
    [InlineData(ParserHostErrorKind.Permanent, typeof(PermanentPortException))]
    [InlineData(ParserHostErrorKind.Cancelled, typeof(OperationCanceledException))]
    public async Task A_failure_the_renderer_reports__keeps_its_kind(ParserHostErrorKind kind, Type expected)
    {
        var (renderer, _, pool) = Create(message => Task.FromResult<ParserHostMessage>(new ErrorMessage(kind, "no") { Id = message.Id }));
        await using var pooled = pool;

        var act = () => renderer.RenderAsync(Request(), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeAssignableTo(expected);
    }

    [Fact]
    public async Task A_process_failure__is_transient_the_first_time_and_permanent_the_second()
    {
        var (renderer, _, pool) = Create(_ => throw new ParserHostFaultException(ParserHostFaultReason.Crashed, "exited", "native failure"));
        await using var pooled = pool;

        await FluentActions.Awaiting(() => renderer.RenderAsync(Request("same"), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<TransientPortException>();
        await FluentActions.Awaiting(() => renderer.RenderAsync(Request("same"), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_process_that_cannot_be_started__is_transient()
    {
        var (renderer, factory, pool) = Create(message => WriteAsync(message));
        await using var pooled = pool;
        factory.Failure = "not installed";

        await FluentActions.Awaiting(() => renderer.RenderAsync(Request(), TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<TransientPortException>();
    }

    [Fact]
    public void Execution__runs_an_isolated_renderer_in_the_parser_host_and_another_as_it_is()
    {
        using var services = new ServiceCollection()
            .AddSingleton(new ParserHostOptions { TemporaryDirectory = _root })
            .AddSingleton<IParserHostChildFactory>(new FakeChildFactory((_, _, _) => Task.FromResult<ParserHostMessage>(new ResultMessage())))
            .AddSingleton<ParserHostPool>()
            .AddSingleton(new PoisonInputTracker(_time, new ParserHostOptions()))
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
            .BuildServiceProvider();
        var execution = new ParserExecution(services);
        var inProcess = new InProcessRenderer();

        execution.For(new IsolatedRenderer()).Should().BeOfType<OutOfProcessThumbnailRenderer>();
        execution.For(inProcess).Should().BeSameAs(inProcess);
    }

    private sealed class IsolatedRenderer : IThumbnailRenderer
    {
        public ThumbnailRendererDescriptor Descriptor { get; } = new() { Id = "test.thumbnail", Formats = ["pdf"], Isolation = IsolationMode.ParserHost };

        public Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Runs in the parser host.");
    }

    private sealed class InProcessRenderer : IThumbnailRenderer
    {
        public ThumbnailRendererDescriptor Descriptor { get; } = new() { Id = "test.inprocess", Formats = ["txt"] };

        public Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken) => Task.FromResult<Thumbnail?>(null);
    }
}
