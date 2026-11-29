using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Component")]
public sealed class OutOfProcessParserTests : IDisposable
{
    private static readonly byte[] _image = [0x89, 0x50, 0x4E, 0x47, 9, 8, 7];

    private readonly string _root = Directory.CreateTempSubdirectory("prismrag-oop-").FullName;
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();
    private readonly InMemoryBlobStore _blobs = new();
    private readonly FakeTimeProvider _time = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (OutOfProcessParser Parser, FakeChildFactory Factory, ParserHostPool Pool) Create(Func<ParseMessage, IProgress<ProgressMessage>?, CancellationToken, Task<ParserHostMessage>> answer, int maximumPages = 5000)
    {
        var options = new ParserHostOptions { TemporaryDirectory = _root, MaximumPages = maximumPages };
        var factory = new FakeChildFactory((request, progress, token) => answer((ParseMessage)request, progress, token));
        var pool = new ParserHostPool(factory, options, NullLogger<ParserHostPool>.Instance);
        return (new OutOfProcessParser(new IsolatedParser(), pool, _blobs, new PoisonInputTracker(_time, options), options), factory, pool);
    }

    private ParseRequest Request(string content, int? maximumPages = null) => new()
    {
        Workspace = _workspace,
        Document = _document,
        File = new SourceFileInfo("report.iso", "iso", content.Length, "application/x-iso"),
        Content = new MemoryStream(Encoding.UTF8.GetBytes(content)),
        Options = new ParserOptions { MaximumPages = maximumPages, Language = "en" },
    };

    private static List<StageProgress> Reports(out IProgress<StageProgress> progress)
    {
        var reports = new List<StageProgress>();
        progress = new Recorder(reports);
        return reports;
    }

    // As a parser host does: the parsed document and an image into the output folder, named in the result.
    private async Task<ParserHostMessage> WriteResultAsync(ParseMessage message, IProgress<ProgressMessage>? progress, string? blobKey = null, string resultFile = "parsed.json")
    {
        progress?.Report(new ProgressMessage("parse", 0.5, "halfway"));
        var key = BlobKey.DocumentImage(_workspace, _document, new string('b', 64), "png");
        var parsed = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "iso", ParserId = "test.isolated", PageCount = 2 },
            Blocks = [new ParagraphBlock(await File.ReadAllTextAsync(message.SourcePath)) { Order = 0 }],
            Images = [new ImageAsset("img-1", key, "image/png", 1, 1)],
        };
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, "parsed.json"), ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed));
        Directory.CreateDirectory(Path.Combine(message.OutputDirectory, "blobs"));
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, "blobs", "00001"), _image);
        return new ResultMessage { Id = message.Id, ResultFile = resultFile, Blobs = [new ParserHostBlob(blobKey ?? key.Value, Path.Combine("blobs", "00001"), "image/png")] };
    }

    [Fact]
    public async Task The_result__is_read_from_the_folder__and_its_images_are_uploaded()
    {
        ParseMessage? seen = null;
        var (parser, _, pool) = Create((message, progress, _) =>
        {
            seen = message;
            return WriteResultAsync(message, progress);
        }, maximumPages: 7);
        await using var pooled = pool;
        var reports = Reports(out var progress);

        var parsed = await parser.ParseAsync(Request("The quick brown fox.", maximumPages: 20), progress, TestContext.Current.CancellationToken);

        parsed.Blocks.Should().ContainSingle().Which.Should().BeOfType<ParagraphBlock>().Which.Text.Should().Be("The quick brown fox.");
        var stored = parsed.Images.Single().Key;
        await using (var image = await _blobs.OpenReadAsync(stored, null, TestContext.Current.CancellationToken))
        {
            using var copy = new MemoryStream();
            await image.CopyToAsync(copy, TestContext.Current.CancellationToken);
            copy.ToArray().Should().Equal(_image);
        }

        (await _blobs.HeadAsync(stored, TestContext.Current.CancellationToken))!.ContentType.Should().Be("image/png");
        reports.Should().ContainSingle().Which.Should().Be(new StageProgress("parse", 0.5, "halfway"));
        seen!.ParserId.Should().Be("test.isolated");
        seen.Workspace.Should().Be(_workspace.ToString());
        seen.File.Hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("The quick brown fox."))));
        seen.Options.MaximumPages.Should().Be(7, "the host's limit is lower than the request's");
        seen.Options.Language.Should().Be("en");
        Path.GetFileName(seen.SourcePath).Should().Be("source.iso");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty("the private folder is removed");
    }

    [Fact]
    public async Task The_parser__is_described_as_the_one_it_runs()
    {
        var (parser, _, pool) = Create((message, progress, _) => WriteResultAsync(message, progress));
        await using var pooled = pool;

        parser.Descriptor.Id.Should().Be("test.isolated");
        parser.CanParse(new SourceFileInfo("a.iso", "iso", 1), new ParserOptions()).Should().BeTrue();
        parser.CanParse(new SourceFileInfo("a.pdf", "pdf", 1), new ParserOptions()).Should().BeFalse();
    }

    [Fact]
    public async Task Cancellation__is_passed_to_the_child()
    {
        var seen = new TaskCompletionSource<CancellationToken>();
        var (parser, _, pool) = Create(async (_, _, token) =>
        {
            seen.TrySetResult(token);
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("Not reached.");
        });
        await using var pooled = pool;
        using var cancellation = new CancellationTokenSource();
        Reports(out var progress);

        var parse = parser.ParseAsync(Request("x"), progress, cancellation.Token);
        var token = await seen.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        await FluentActions.Awaiting(() => parse).Should().ThrowAsync<OperationCanceledException>();
        token.IsCancellationRequested.Should().BeTrue();
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ParserHostErrorKind.Transient, typeof(TransientPortException))]
    [InlineData(ParserHostErrorKind.Permanent, typeof(PermanentPortException))]
    [InlineData(ParserHostErrorKind.Cancelled, typeof(OperationCanceledException))]
    public async Task A_failure_the_parser_reports__keeps_its_kind(ParserHostErrorKind kind, Type expected)
    {
        var (parser, factory, pool) = Create((message, _, _) => Task.FromResult<ParserHostMessage>(new ErrorMessage(kind, "The parser said no.") { Id = message.Id }));
        await using var pooled = pool;
        Reports(out var progress);

        var parse = async () => await parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken);

        (await parse.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(expected);
        factory.Started.Single().Disposed.Should().BeFalse("a failure the parser reports is not the process's");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task A_process_failure__is_transient_the_first_time_and_permanent_the_second_for_the_same_input()
    {
        var (parser, factory, pool) = Create((_, _, _) => throw new ParserHostFaultException(ParserHostFaultReason.Crashed, "The parser host process exited with code 134.", "native failure"));
        await using var pooled = pool;
        Reports(out var progress);

        var first = async () => await parser.ParseAsync(Request("same"), progress, TestContext.Current.CancellationToken);
        var second = async () => await parser.ParseAsync(Request("same"), progress, TestContext.Current.CancellationToken);
        var other = async () => await parser.ParseAsync(Request("other"), progress, TestContext.Current.CancellationToken);

        (await first.Should().ThrowExactlyAsync<TransientPortException>()).WithMessage("*tried again*exited with code 134*").Which.InnerException.Should().BeOfType<ParserHostFaultException>();
        await second.Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*failed on it twice*");
        await other.Should().ThrowExactlyAsync<TransientPortException>("another input has not failed before");
        factory.Started.Should().HaveCount(3).And.OnlyContain(child => child.Disposed, "a process that failed is never used again");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task A_process_that_cannot_be_started__fails_the_parse_as_transient()
    {
        var (parser, factory, pool) = Create((message, progress, _) => WriteResultAsync(message, progress));
        await using var pooled = pool;
        factory.Failure = "The parser host is not installed.";
        Reports(out var progress);

        var parse = async () => await parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken);

        await parse.Should().ThrowExactlyAsync<TransientPortException>().WithMessage("The parser host could not be started: The parser host is not installed.");
    }

    [Fact]
    public async Task A_blob_outside_the_document__is_refused()
    {
        var (parser, _, pool) = Create((message, progress, _) => WriteResultAsync(message, progress, blobKey: BlobKey.DocumentImage(_workspace, DocumentId.New(), new string('c', 64), "png").Value));
        await using var pooled = pool;
        Reports(out var progress);

        var parse = async () => await parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken);

        await parse.Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*outside the document*");
    }

    [Theory]
    [InlineData("../escape.json")]
    [InlineData("missing.json")]
    public async Task A_result_file_the_process_did_not_write_in_its_folder__is_refused(string resultFile)
    {
        var (parser, _, pool) = Create((message, progress, _) => WriteResultAsync(message, progress, resultFile: resultFile));
        await using var pooled = pool;
        Reports(out var progress);

        var parse = async () => await parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken);

        await parse.Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*not one it wrote*");
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task A_result_without_a_document_or_with_one_that_cannot_be_read__is_refused()
    {
        var empty = Create((message, _, _) => Task.FromResult<ParserHostMessage>(new ResultMessage { Id = message.Id }));
        var broken = Create(async (message, _, token) =>
        {
            await File.WriteAllTextAsync(Path.Combine(message.OutputDirectory, "parsed.json"), "{ not a document", token);
            return new ResultMessage { Id = message.Id, ResultFile = "parsed.json" };
        });
        var other = Create((message, _, _) => Task.FromResult<ParserHostMessage>(new ProgressMessage("parse", 1) { Id = message.Id }));
        await using var a = empty.Pool;
        await using var b = broken.Pool;
        await using var c = other.Pool;
        Reports(out var progress);

        await FluentActions.Awaiting(() => empty.Parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*no parsed document*");
        await FluentActions.Awaiting(() => broken.Parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*cannot be read*");
        await FluentActions.Awaiting(() => other.Parser.ParseAsync(Request("x"), progress, TestContext.Current.CancellationToken)).Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*not a result*");
    }

    [Fact]
    public async Task A_file_without_an_extension__is_copied_as_the_source()
    {
        string? source = null;
        var (parser, _, pool) = Create((message, progress, _) =>
        {
            source = message.SourcePath;
            return WriteResultAsync(message, progress);
        });
        await using var pooled = pool;
        Reports(out var progress);
        var request = Request("plain") with { File = new SourceFileInfo("README", string.Empty, 5) { Hash = PrismRag.SharedKernel.ContentHash.OfString("given") } };

        await parser.ParseAsync(request, progress, TestContext.Current.CancellationToken);

        Path.GetFileName(source).Should().Be("source");
    }

    [Fact]
    public async Task A_private_folder_that_is_gone__counts_as_removed()
    {
        (await PrivateDirectory.DeleteAsync(Path.Combine(_root, "never-made"), TestContext.Current.CancellationToken)).Should().BeTrue();
    }

    private sealed class Recorder(List<StageProgress> reports) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => reports.Add(value);
    }
}
