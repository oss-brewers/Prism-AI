using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.ParserHost.Tests;

/// <summary>A parser whose behaviour the test gives.</summary>
internal sealed class ScriptedParser(string id, Func<ParseRequest, IProgress<StageProgress>, CancellationToken, Task<ParsedDocument>> parse) : IDocumentParser
{
    public ParserDescriptor Descriptor { get; } = new() { Id = id, DisplayName = id, Version = "1", Formats = ["txt"], Isolation = IsolationMode.ParserHost };

    public ParseRequest? Last { get; private set; }

    public bool CanParse(SourceFileInfo file, ParserOptions options) => true;

    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        Last = request;
        return parse(request, progress, cancellationToken);
    }

    public static ParsedDocument Document(string text) => new()
    {
        Info = new DocumentInfo { SourceFormat = "txt", ParserId = "scripted" },
        Blocks = [new ParagraphBlock(text) { Order = 0 }],
    };
}

/// <summary>A layout analyser that finds one region on every page.</summary>
internal sealed class OneRegionAnalyzer : ILayoutAnalyzer
{
    public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "test.layout", DisplayName = "Test layout" };

    public PageImage? Last { get; private set; }

    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken)
    {
        Last = page;
        return Task.FromResult(new PageLayout(page.PageIndex, [new LayoutRegion(LayoutRegionKind.Title, new BoundingBox(1, 2, 3, 4), 0.9) { Text = options.RecogniseText ? "Title" : null }]));
    }
}

/// <summary>A host loop in this process, spoken to over pipes as a worker would.</summary>
internal sealed class LoopSession : IAsyncDisposable
{
    private readonly Pipe _toChild = new();
    private readonly Pipe _fromChild = new();
    private readonly ParserHostFrameWriter _writer;

    private LoopSession(RequestBlobStore blobs, IEnumerable<IDocumentParser> parsers, IEnumerable<ILayoutAnalyzer> analyzers, ParserHostOptions limits, IEnumerable<IThumbnailRenderer> renderers, IEnumerable<IPageRenderer> pages)
    {
        _writer = new ParserHostFrameWriter(_toChild.Writer.AsStream());
        Reader = new ParserHostFrameReader(_fromChild.Reader.AsStream());
        var loop = new HostLoop(_toChild.Reader.AsStream(), _fromChild.Writer.AsStream(), new ParseRequestHandler(parsers, blobs, limits), new AnalyzePageRequestHandler(analyzers, limits), NullLogger<HostLoop>.Instance, new ThumbnailRequestHandler(renderers), new RenderPagesRequestHandler(pages, limits));
        Run = loop.RunAsync(TestContext.Current.CancellationToken);
    }

    public ParserHostFrameReader Reader { get; }

    public Task<int> Run { get; }

    public ReadyMessage Ready { get; private set; } = null!;

    public static async Task<LoopSession> StartAsync(IEnumerable<IDocumentParser>? parsers = null, IEnumerable<ILayoutAnalyzer>? analyzers = null, ParserHostOptions? limits = null, RequestBlobStore? blobs = null, IEnumerable<IThumbnailRenderer>? renderers = null, IEnumerable<IPageRenderer>? pages = null)
    {
        var session = new LoopSession(blobs ?? new RequestBlobStore(TimeProvider.System), parsers ?? [], analyzers ?? [], limits ?? new ParserHostOptions(), renderers ?? [], pages ?? []);
        session.Ready = (ReadyMessage)(await session.NextAsync())!;
        return session;
    }

    public async Task SendAsync(ParserHostMessage message) => await _writer.WriteAsync(message, TestContext.Current.CancellationToken);

    public async Task SendRawAsync(byte[] bytes)
    {
        await _toChild.Writer.WriteAsync(bytes, TestContext.Current.CancellationToken);
        await _toChild.Writer.FlushAsync(TestContext.Current.CancellationToken);
    }

    public async Task<ParserHostMessage?> NextAsync() => await Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    /// <summary>Reads up to the reply of an operation, and returns the reports and the reply.</summary>
    public async Task<(List<ProgressMessage> Reports, ParserHostMessage Reply)> ReplyAsync()
    {
        var reports = new List<ProgressMessage>();
        while (true)
        {
            var message = await NextAsync();
            if (message is ProgressMessage report)
            {
                reports.Add(report);
                continue;
            }

            return (reports, message!);
        }
    }

    public async Task<int> EndAsync()
    {
        await _toChild.Writer.CompleteAsync();
        return await Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _toChild.Writer.CompleteAsync();
        try
        {
            await Run.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
        }

        _writer.Dispose();
    }
}

[Trait("Category", "Unit")]
public sealed class HostLoopTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-loop-").FullName;
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ParseMessage Parse(string parser = "test.scripted", string id = "op-1", string content = "Hello from the source.", int? maximumPages = null)
    {
        var source = Path.Combine(_folder, $"{id}.txt");
        File.WriteAllText(source, content);
        return new ParseMessage
        {
            Id = id,
            ParserId = parser,
            Workspace = _workspace.ToString(),
            Document = _document.ToString(),
            File = new ParserHostFile("notes.txt", "txt", content.Length, "text/plain", new string('c', 64)),
            SourcePath = source,
            OutputDirectory = Path.Combine(_folder, id, "out"),
            Options = new ParserHostParseOptions(JsonDocument.Parse("""{"mode":"fast"}""").RootElement, "fr", maximumPages, RemoveHeadersAndFooters: false),
        };
    }

    [Fact]
    public async Task The_host__announces_its_protocol_version_and_what_it_runs()
    {
        await using var session = await LoopSession.StartAsync([new ScriptedParser("b.parser", (_, _, _) => throw new NotSupportedException()), new ScriptedParser("a.parser", (_, _, _) => throw new NotSupportedException())], [new OneRegionAnalyzer()]);

        session.Ready.ProtocolVersion.Should().Be(ParserHostProtocol.Version);
        session.Ready.ProcessId.Should().Be(Environment.ProcessId);
        session.Ready.Parsers.Should().Equal("a.parser", "b.parser");
        session.Ready.Analyzers.Should().Equal("test.layout");
    }

    [Fact]
    public async Task A_ping__is_answered_with_an_empty_result()
    {
        await using var session = await LoopSession.StartAsync();

        await session.SendAsync(new PingMessage { Id = "ping-1" });

        (await session.NextAsync()).Should().BeEquivalentTo(new ResultMessage { Id = "ping-1" });
    }

    [Fact]
    public async Task A_parse__reports_its_progress__writes_the_document_and_names_the_blobs_it_stored()
    {
        var blobs = new RequestBlobStore(TimeProvider.System);
        var parser = new ScriptedParser("test.scripted", async (request, progress, token) =>
        {
            progress.Report(new StageProgress("parse", 0.25, "page 1"));
            progress.Report(new StageProgress("parse", 0.75, "page 3"));
            using var reader = new StreamReader(request.Content);
            var text = await reader.ReadToEndAsync(token);
            using var image = new MemoryStream([1, 2, 3]);
            await blobs.PutAsync(BlobKey.DocumentImage(request.Workspace, request.Document, new string('d', 64), "png"), image, new BlobPutOptions { ContentType = "image/png" }, token);
            return ScriptedParser.Document(text);
        });
        await using var session = await LoopSession.StartAsync([parser], limits: new ParserHostOptions { MaximumPages = 12 }, blobs: blobs);
        var message = Parse(maximumPages: 40);

        await session.SendAsync(message);
        var (reports, reply) = await session.ReplyAsync();

        reports.Should().Equal(new ProgressMessage("parse", 0.25, "page 1") { Id = "op-1" }, new ProgressMessage("parse", 0.75, "page 3") { Id = "op-1" });
        var result = reply.Should().BeOfType<ResultMessage>().Subject;
        result.Id.Should().Be("op-1");
        result.ResultFile.Should().Be(ParseRequestHandler.ResultFile);
        var parsed = ParsedDocumentSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, result.ResultFile!), TestContext.Current.CancellationToken));
        parsed.Blocks.OfType<ParagraphBlock>().Single().Text.Should().Be("Hello from the source.");
        var blob = result.Blobs.Should().ContainSingle().Subject;
        blob.ContentType.Should().Be("image/png");
        (await File.ReadAllBytesAsync(Path.Combine(message.OutputDirectory, blob.File), TestContext.Current.CancellationToken)).Should().Equal(1, 2, 3);
        parser.Last!.Workspace.Should().Be(_workspace);
        parser.Last.Document.Should().Be(_document);
        parser.Last.File.Hash!.Value.ToHex().Should().Be(new string('c', 64));
        parser.Last.Options.MaximumPages.Should().Be(12);
        parser.Last.Options.Language.Should().Be("fr");
        parser.Last.Options.RemoveHeadersAndFooters.Should().BeFalse();
        parser.Last.Options.Settings!.Value.GetProperty("mode").GetString().Should().Be("fast");
    }

    [Theory]
    [InlineData("transient", ParserHostErrorKind.Transient, "The service is busy.")]
    [InlineData("permanent", ParserHostErrorKind.Permanent, "The file is damaged.")]
    [InlineData("throw", ParserHostErrorKind.Permanent, "The file could not be parsed: Index out of range.")]
    public async Task A_parser_failure__is_answered_with_its_kind(string failure, ParserHostErrorKind kind, string text)
    {
        var parser = new ScriptedParser("test.scripted", (_, _, _) => failure switch
        {
            "transient" => throw new TransientPortException("The service is busy."),
            "permanent" => throw new PermanentPortException("The file is damaged."),
            _ => throw new InvalidOperationException("Index out of range."),
        });
        await using var session = await LoopSession.StartAsync([parser]);

        await session.SendAsync(Parse());

        (await session.ReplyAsync()).Reply.Should().Be(new ErrorMessage(kind, text) { Id = "op-1" });
    }

    [Fact]
    public async Task A_parser_or_source_the_host_does_not_have__is_answered_as_permanent()
    {
        await using var session = await LoopSession.StartAsync([new ScriptedParser("test.scripted", (_, _, _) => throw new NotSupportedException())]);
        var missing = Parse(id: "op-2") with { SourcePath = Path.Combine(_folder, "gone.txt") };

        await session.SendAsync(Parse(parser: "no.such"));
        var unknown = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(missing);
        var absent = (ErrorMessage)(await session.ReplyAsync()).Reply;

        unknown.Kind.Should().Be(ParserHostErrorKind.Permanent);
        unknown.Message.Should().Contain("no parser 'no.such'").And.Contain("test.scripted");
        absent.Message.Should().Contain("does not exist");
    }

    [Fact]
    public async Task A_cancelled_operation__ends_with_an_error_of_kind_cancelled__and_a_cancel_for_another_is_ignored()
    {
        var started = new TaskCompletionSource();
        var parser = new ScriptedParser("test.scripted", async (_, _, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("Not reached.");
        });
        await using var session = await LoopSession.StartAsync([parser]);

        await session.SendAsync(Parse());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await session.SendAsync(new CancelMessage { Id = "another" });
        await session.SendAsync(new PingMessage { Id = "ping" });
        (await session.NextAsync()).Should().BeEquivalentTo(new ResultMessage { Id = "ping" }, "a ping is answered while an operation runs");
        await session.SendAsync(new CancelMessage { Id = "op-1" });

        (await session.ReplyAsync()).Reply.Should().Be(new ErrorMessage(ParserHostErrorKind.Cancelled, "The operation was cancelled.") { Id = "op-1" });
    }

    [Fact]
    public async Task A_second_operation_while_one_runs__is_refused__and_the_first_completes()
    {
        var release = new TaskCompletionSource();
        var parser = new ScriptedParser("test.scripted", async (_, _, _) =>
        {
            await release.Task;
            return ScriptedParser.Document("done");
        });
        await using var session = await LoopSession.StartAsync([parser]);

        await session.SendAsync(Parse(id: "first"));
        await session.SendAsync(Parse(id: "second"));
        var refused = await session.NextAsync();
        release.SetResult();
        var completed = (await session.ReplyAsync()).Reply;

        refused.Should().Be(new ErrorMessage(ParserHostErrorKind.Permanent, "The parser host runs one operation at a time.") { Id = "second" });
        completed.Should().BeOfType<ResultMessage>().Which.Id.Should().Be("first");
    }

    [Fact]
    public async Task Running_out_of_memory__ends_the_host_with_the_fatal_exit_code()
    {
#pragma warning disable CA2201 // The test stands for the runtime, which throws it when the heap limit is reached.
        await using var session = await LoopSession.StartAsync([new ScriptedParser("test.scripted", (_, _, _) => throw new OutOfMemoryException())]);
#pragma warning restore CA2201

        await session.SendAsync(Parse());

        (await session.Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.Fatal);
    }

    [Fact]
    public async Task Shutdown_or_the_end_of_the_input__stops_the_host()
    {
        await using var told = await LoopSession.StartAsync();
        await using var ended = await LoopSession.StartAsync();

        await told.SendAsync(new ShutdownMessage());

        (await told.Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.Stopped);
        (await ended.EndAsync()).Should().Be(ParserHostExitCodes.Stopped);
    }

    [Fact]
    public async Task Shutdown_while_an_operation_runs__cancels_it()
    {
        var cancelled = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var parser = new ScriptedParser("test.scripted", async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                cancelled.TrySetResult();
            }

            throw new InvalidOperationException("Not reached.");
        });
        await using var session = await LoopSession.StartAsync([parser]);

        await session.SendAsync(Parse());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await session.SendAsync(new ShutdownMessage());

        (await session.Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.Stopped);
        cancelled.Task.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task Bytes_that_are_not_a_message__end_the_host_with_the_protocol_exit_code()
    {
        await using var session = await LoopSession.StartAsync();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, 3);

        await session.SendRawAsync([.. header, .. Encoding.UTF8.GetBytes("abc")]);

        (await session.Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.ProtocolError);
    }

    [Fact]
    public async Task An_operation_without_an_id__ends_the_host_with_the_protocol_exit_code()
    {
        await using var session = await LoopSession.StartAsync();

        await session.SendAsync(Parse() with { Id = null });

        (await session.Run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.ProtocolError);
    }

    [Fact]
    public async Task A_message_the_host_does_not_take__is_answered_with_an_error()
    {
        await using var session = await LoopSession.StartAsync();

        await session.SendAsync(new ResultMessage { Id = "odd" });

        var error = (ErrorMessage)(await session.NextAsync())!;
        error.Id.Should().Be("odd");
        error.Message.Should().Contain("ResultMessage");
    }

    [Fact]
    public async Task A_page__is_analysed_into_a_layout_file()
    {
        var analyzer = new OneRegionAnalyzer();
        await using var session = await LoopSession.StartAsync(analyzers: [analyzer]);
        var image = Path.Combine(_folder, "page.png");
        await File.WriteAllBytesAsync(image, [7, 7, 7], TestContext.Current.CancellationToken);
        var output = Path.Combine(_folder, "layout-out");

        await session.SendAsync(new AnalyzePageMessage { Id = "page-1", AnalyzerId = "test.layout", ImagePath = image, OutputDirectory = output, PageIndex = 4, Width = 10, Height = 20, Dpi = 150, RecogniseText = false });
        var result = (ResultMessage)(await session.ReplyAsync()).Reply;

        result.ResultFile.Should().Be(AnalyzePageRequestHandler.ResultFile);
        var layout = JsonSerializer.Deserialize<PageLayout>(await File.ReadAllBytesAsync(Path.Combine(output, result.ResultFile!), TestContext.Current.CancellationToken), ParserHostProtocol.SerializerOptions)!;
        layout.PageIndex.Should().Be(4);
        layout.Regions.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Kind = LayoutRegionKind.Title, Box = new BoundingBox(1, 2, 3, 4), Text = (string?)null });
        analyzer.Last!.Data.ToArray().Should().Equal(7, 7, 7);
        analyzer.Last.Dpi.Should().Be(150);
    }

    [Fact]
    public async Task A_page_beyond_the_pixel_limit_or_for_an_unknown_analyser__is_refused()
    {
        await using var session = await LoopSession.StartAsync(analyzers: [new OneRegionAnalyzer()], limits: new ParserHostOptions { MaximumPixelsPerPage = 100 });

        await session.SendAsync(new AnalyzePageMessage { Id = "big", AnalyzerId = "test.layout", ImagePath = "x.png", OutputDirectory = _folder, Width = 20, Height = 20 });
        var big = (ErrorMessage)(await session.ReplyAsync()).Reply;
        await session.SendAsync(new AnalyzePageMessage { Id = "none", AnalyzerId = "no.such", ImagePath = "x.png", OutputDirectory = _folder });
        var none = (ErrorMessage)(await session.ReplyAsync()).Reply;

        big.Message.Should().Be("The page image has 400 pixels, more than the limit of 100.");
        none.Message.Should().Contain("no layout analyser 'no.such'");
    }
}
