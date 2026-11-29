using System.Net;
using System.Text;
using NSubstitute;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Docling.Tests;

/// <summary>
/// A parsing service in this process: it speaks the remote parser protocol or docling-serve's, takes each file, says the
/// job is running once, then answers a document made from the file's text (one heading, one paragraph per line).
/// </summary>
internal sealed class FakeService(bool docling) : HttpMessageHandler
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _polls = new(StringComparer.Ordinal);

    public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

    public List<string> Paths { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Paths.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
        if (Override?.Invoke(request) is { } scripted)
        {
            return scripted;
        }

        if (request.Method == HttpMethod.Post)
        {
            var form = (MultipartFormDataContent)request.Content!;
            var file = form.First(part => part.Headers.ContentDisposition?.Name?.Trim('"') is "file" or "files");
            var text = Encoding.UTF8.GetString(await file.ReadAsByteArrayAsync(cancellationToken));
            var job = "job-" + (_texts.Count + 1);
            _texts[job] = text;
            return Json(docling ? $$"""{"task_id":"{{job}}","task_status":"pending"}""" : $$"""{"jobId":"{{job}}"}""", HttpStatusCode.Accepted);
        }

        var path = request.RequestUri.AbsolutePath;
        var id = path.Split('/')[^1];
        if (docling && path.Contains("/v1/result/", StringComparison.Ordinal))
        {
            return Json(System.Text.Json.JsonSerializer.Serialize(new { document = new { md_content = Markdown(_texts[id]) }, status = "success" }));
        }

        var polls = _polls[id] = _polls.GetValueOrDefault(id) + 1;
        if (_texts[id].StartsWith("FAIL", StringComparison.Ordinal))
        {
            return Json(docling ? """{"task_status":"failure"}""" : """{"status":"failed","error":"The file is damaged."}""");
        }

        if (polls == 1)
        {
            return Json(docling ? """{"task_status":"started"}""" : """{"status":"running"}""");
        }

        if (docling)
        {
            return Json("""{"task_status":"success"}""");
        }

        var lines = _texts[id].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var parsed = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "pdf", ParserId = "remote" },
            Blocks = [new HeadingBlock(1, lines[0]) { Order = 0 }, .. lines.Skip(1).Select((line, index) => (Block)new ParagraphBlock(line) { Order = index + 1 })],
        };
        return Json($$"""{"status":"succeeded","result":{{ParsedDocumentSerializer.Serialize(parsed)}}}""");
    }

    private static string Markdown(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return "# " + lines[0] + "\n\n" + string.Join("\n\n", lines.Skip(1));
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

internal static class Remote
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Docling.Tests/Fixtures";

    public static RemoteParser Parser(HttpMessageHandler handler, string protocol, TimeSpan? timeout = null)
    {
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(RemoteParser.ClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var options = new RemoteParserOptions { Endpoint = new Uri("https://parser.test/"), Protocol = protocol, PollInterval = TimeSpan.FromMilliseconds(1), ApiKey = "remote-key" };

        // The fake service reads text, so the fixtures are text files.
        options.Formats.Add("txt");
        if (timeout is { } limit)
        {
            options.Timeout = limit;
        }

        return new RemoteParser(clients, options, TimeProvider.System);
    }

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, string text)
    {
        var content = Encoding.UTF8.GetBytes(text);
        using var stream = new MemoryStream(content);
        return await parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo("file.txt", "txt", content.Length, "text/plain"), Content = stream },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }
}

public sealed class PrismRagRemoteFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = Remote.Parser(new FakeService(docling: false), RemoteParserOptions.PrismRagProtocol);

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Remote.Root, "*.txt");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("txt", "FAIL: damaged"u8.ToArray())];
}

public sealed class DoclingServeFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = Remote.Parser(new FakeService(docling: true), RemoteParserOptions.DoclingServeProtocol);

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Remote.Root, "*.txt");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("txt", "FAIL: damaged"u8.ToArray())];
}

[Trait("Category", "Conformance")]
public sealed class RemoteParserConformance(PrismRagRemoteFixture fixture) : DocumentParserConformanceTests<PrismRagRemoteFixture>(fixture), IClassFixture<PrismRagRemoteFixture>;

[Trait("Category", "Conformance")]
public sealed class DoclingServeParserConformance(DoclingServeFixture fixture) : DocumentParserConformanceTests<DoclingServeFixture>(fixture), IClassFixture<DoclingServeFixture>;

[Trait("Category", "Unit")]
public sealed class RemoteParserTests
{
    [Theory]
    [InlineData(RemoteParserOptions.PrismRagProtocol)]
    [InlineData(RemoteParserOptions.DoclingServeProtocol)]
    public async Task A_job__is_polled_until_it_ends_and_its_result_mapped(string protocol)
    {
        var service = new FakeService(protocol == RemoteParserOptions.DoclingServeProtocol);

        var document = await Remote.ParseAsync(Remote.Parser(service, protocol), "Tariffs\nThe new price applies next month.");

        document.Blocks.Select(block => block is HeadingBlock heading ? heading.Text : ((ParagraphBlock)block).Text).Should().Equal("Tariffs", "The new price applies next month.");
        (document.Info.ParserId, document.Info.SourceFormat).Should().Be(("docling.remote", "txt"));
        service.Paths.Count(path => path.StartsWith("GET", StringComparison.Ordinal)).Should().BeGreaterThanOrEqualTo(2, "the job was polled while it ran");
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.UnsupportedMediaType, typeof(PermanentPortException))]
    public async Task A_service_error__is_mapped_to_its_kind(HttpStatusCode status, Type expected)
    {
        var service = new FakeService(docling: false) { Override = _ => new HttpResponseMessage(status) { Content = new StringContent("no") } };

        var act = () => Remote.ParseAsync(Remote.Parser(service, RemoteParserOptions.PrismRagProtocol), "x");

        (await act.Should().ThrowAsync<PortException>()).Which.Should().BeOfType(expected);
    }

    [Fact]
    public async Task A_job_that_never_ends__times_out()
    {
        var service = new FakeService(docling: false) { Override = request => request.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"running"}""") } : null };

        var act = () => Remote.ParseAsync(Remote.Parser(service, RemoteParserOptions.PrismRagProtocol, TimeSpan.FromSeconds(1)), "x");

        await act.Should().ThrowAsync<TimeoutPortException>();
    }

    [Fact]
    public async Task An_unreachable_service__is_transient()
    {
        var service = new FakeService(docling: false) { Override = _ => throw new HttpRequestException("refused") };

        await FluentActions.Awaiting(() => Remote.ParseAsync(Remote.Parser(service, RemoteParserOptions.PrismRagProtocol), "x")).Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task The_key__goes_as_a_bearer_token()
    {
        HttpRequestMessage? seen = null;
        var service = new FakeService(docling: false) { Override = request => { seen ??= request; return null; } };

        await Remote.ParseAsync(Remote.Parser(service, RemoteParserOptions.PrismRagProtocol), "Title\nBody");

        seen!.Headers.Authorization!.ToString().Should().Be("Bearer remote-key");
    }

    [Fact]
    public void Without_an_endpoint__nothing_is_parsed()
    {
        var parser = new RemoteParser(Substitute.For<IHttpClientFactory>(), new RemoteParserOptions(), TimeProvider.System);

        parser.CanParse(new SourceFileInfo("a.pdf", "pdf", 1), new ParserOptions()).Should().BeFalse();
        parser.Descriptor.Isolation.Should().Be(IsolationMode.Remote);
    }
}
