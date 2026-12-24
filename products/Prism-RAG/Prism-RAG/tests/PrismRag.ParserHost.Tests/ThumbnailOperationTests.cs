using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.ParserHost.Tests;

/// <summary>A thumbnail renderer that answers with the bytes it read, or with nothing for an empty file.</summary>
internal sealed class EchoRenderer : IThumbnailRenderer
{
    public ThumbnailRendererDescriptor Descriptor { get; } = new() { Id = "test.thumbnail", Formats = ["pdf"], Isolation = IsolationMode.ParserHost };

    public int? MaximumEdge { get; private set; }

    public async Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        MaximumEdge = request.MaximumEdge;
        using var copy = new MemoryStream();
        await request.Content.CopyToAsync(copy, cancellationToken);
        return copy.Length == 0 ? null : copy.Length == 1 ? throw new PermanentPortException("Unreadable.") : new Thumbnail(copy.ToArray(), "image/png", 3, 4);
    }
}

[Trait("Category", "Unit")]
public sealed class ThumbnailOperationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-thumbnail-op-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Source(byte[] content)
    {
        var path = Path.Combine(_folder, $"source-{content.Length}.pdf");
        File.WriteAllBytes(path, content);
        return path;
    }

    private ThumbnailMessage Message(string id, string source, string renderer = "test.thumbnail") => new()
    {
        Id = id,
        RendererId = renderer,
        File = new ParserHostFile("report.pdf", "pdf", 3),
        SourcePath = source,
        OutputDirectory = Path.Combine(_folder, "out-" + id),
        MaximumEdge = 64,
    };

    [Fact]
    public async Task A_thumbnail__is_written_with_its_description()
    {
        var renderer = new EchoRenderer();
        await using var session = await LoopSession.StartAsync(renderers: [renderer]);

        var message = Message("thumb", Source([1, 2, 3]));
        await session.SendAsync(message);
        var result = (ResultMessage)(await session.ReplyAsync()).Reply;

        result.ResultFile.Should().Be(ThumbnailRequestHandler.ResultFile);
        var described = JsonSerializer.Deserialize<ThumbnailResult>(await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, result.ResultFile!), TestContext.Current.CancellationToken), ParserHostProtocol.SerializerOptions)!;
        (described.MediaType, described.Width, described.Height).Should().Be(("image/png", 3, 4));
        (await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, described.File), TestContext.Current.CancellationToken)).Should().Equal(1, 2, 3);
        renderer.MaximumEdge.Should().Be(64);
    }

    [Fact]
    public async Task A_file_with_nothing_to_show__gives_a_result_without_a_file()
    {
        await using var session = await LoopSession.StartAsync(renderers: [new EchoRenderer()]);

        await session.SendAsync(Message("empty", Source([])));

        ((ResultMessage)(await session.ReplyAsync()).Reply).ResultFile.Should().BeNull();
    }

    [Fact]
    public async Task An_unknown_renderer_a_missing_source_or_an_unreadable_file__is_refused_as_permanent()
    {
        await using var session = await LoopSession.StartAsync(renderers: [new EchoRenderer()]);

        await session.SendAsync(Message("unknown", Source([1, 2]), "no.such"));
        var unknown = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(Message("missing", Path.Combine(_folder, "absent.pdf")));
        var missing = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(Message("unreadable", Source([9])));
        var unreadable = (ErrorMessage)(await session.ReplyAsync()).Reply;

        new[] { unknown, missing, unreadable }.Should().OnlyContain(error => error.Kind == ParserHostErrorKind.Permanent);
        unknown.Message.Should().Contain("no.such");
        unreadable.Message.Should().Be("Unreadable.");
    }

    [Fact]
    public async Task A_host_without_renderers__refuses_the_operation()
    {
        await using var session = await LoopSession.StartAsync();

        await session.SendAsync(Message("none", Source([1, 2])));

        ((ErrorMessage)(await session.ReplyAsync()).Reply).Kind.Should().Be(ParserHostErrorKind.Permanent);
    }
}
