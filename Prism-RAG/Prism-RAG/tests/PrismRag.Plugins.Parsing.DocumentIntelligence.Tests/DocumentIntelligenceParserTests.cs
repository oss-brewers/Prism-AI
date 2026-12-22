using System.Net;
using System.Security.Cryptography;
using System.Text;
using NSubstitute;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.DocumentIntelligence.Tests;

/// <summary>
/// The service as its recordings answer: a POST is accepted with an operation named by the SHA-256 of the file; the first
/// poll says it is running, the next answers the recording of that file (<c>{file}.analysis.json</c> beside it).
/// </summary>
internal sealed class RecordedService : HttpMessageHandler
{
    private readonly Dictionary<string, string> _recordings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _polls = new(StringComparer.Ordinal);

    public RecordedService(string folder)
    {
        foreach (var recording in Directory.GetFiles(folder, "*.analysis.json"))
        {
            var file = recording[..^".analysis.json".Length];
            _recordings[Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))] = File.ReadAllText(recording);
        }
    }

    public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

    public List<HttpRequestMessage> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Override?.Invoke(request) is { } scripted)
        {
            return scripted;
        }

        if (request.Method == HttpMethod.Post)
        {
            var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            var accepted = new HttpResponseMessage(HttpStatusCode.Accepted);
            accepted.Headers.Add("Operation-Location", $"https://di.test/documentintelligence/documentModels/prebuilt-layout/analyzeResults/{Convert.ToHexStringLower(SHA256.HashData(body))}?api-version=2024-11-30");
            return accepted;
        }

        var operation = request.RequestUri!.AbsolutePath.Split('/')[^1];
        var polls = _polls[operation] = _polls.GetValueOrDefault(operation) + 1;
        var answer = polls == 1 ? """{"status":"running"}""" : _recordings.TryGetValue(operation, out var recording) ? recording : """{"status":"failed","error":{"code":"InvalidContent","message":"The file is corrupted or format is unsupported."}}""";
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
        return response;
    }
}

internal static class Service
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.DocumentIntelligence.Tests/Fixtures";

    public static DocumentIntelligenceOptions Options { get; } = new() { Endpoint = new Uri("https://di.test/"), ApiKey = "test-key", PollInterval = TimeSpan.Zero };

    public static DocumentIntelligenceParser Parser(HttpMessageHandler handler, DocumentIntelligenceOptions? options = null)
    {
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(DocumentIntelligenceParser.ClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        return new DocumentIntelligenceParser(clients, options ?? Options, TimeProvider.System);
    }

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, byte[] content, ParserOptions? options = null)
    {
        using var stream = new MemoryStream(content);
        return await parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo("file.pdf", "pdf", content.Length), Content = stream, Options = options ?? new ParserOptions() },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }
}

public sealed class DocumentIntelligenceFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = Service.Parser(new RecordedService(SolutionRoot.Combine(Service.Root)));

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Service.Root, "*.pdf");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("pdf", "not a pdf"u8.ToArray())];
}

[Trait("Category", "Conformance")]
public sealed class DocumentIntelligenceParserConformance(DocumentIntelligenceFixture fixture) : DocumentParserConformanceTests<DocumentIntelligenceFixture>(fixture), IClassFixture<DocumentIntelligenceFixture>
{
    private static Task<byte[]> ReportAsync() => File.ReadAllBytesAsync(SolutionRoot.Combine($"{Service.Root}/report.pdf"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Roles__are_mapped_to_block_kinds_and_held_paragraphs_are_read_once()
    {
        var document = await Service.ParseAsync(Fixture.Parser, await ReportAsync());

        document.Blocks.Select(block => (block.GetType().Name, Text(block))).Should().Equal(
            (nameof(HeadingBlock), "Annual energy report"),
            (nameof(HeadingBlock), "1 Introduction"),
            (nameof(ParagraphBlock), "The report covers the energy sources of the region."),
            (nameof(TableBlock), "Table 1: Output by source"),
            (nameof(ParagraphBlock), "Figure 1: The grid of the region"),
            (nameof(HeadingBlock), "2 Sources"),
            (nameof(ParagraphBlock), "Solar and wind produced more than half of the electricity."));
        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Level).Should().Equal(1, 2, 2);
        (document.Info.PageCount, document.Info.Language).Should().Be((2, "en"));
    }

    [Fact]
    public async Task Running_headers_and_footers__are_kept_when_asked()
    {
        var document = await Service.ParseAsync(Fixture.Parser, await ReportAsync(), new ParserOptions { RemoveHeadersAndFooters = false });

        document.Blocks.OfType<HeaderFooterBlock>().Select(block => (block.IsHeader, block.Text)).Should().Equal((true, "Energy report 2026"), (false, "Page 2"));
    }

    [Fact]
    public async Task Table_cells__keep_their_header_kind_and_the_html_its_header_row()
    {
        var table = (await Service.ParseAsync(Fixture.Parser, await ReportAsync())).Blocks.OfType<TableBlock>().Single();

        table.Cells.Should().Contain(new TableCell(0, 1, "Share", IsHeader: true)).And.Contain(new TableCell(2, 1, "24 %"));
        table.Html.Should().Contain("<th>Source</th>").And.Contain("<td>31 %</td>");
    }

    [Fact]
    public async Task Polygons__become_boxes_in_points_on_their_pages()
    {
        var document = await Service.ParseAsync(Fixture.Parser, await ReportAsync());

        var title = document.Blocks.OfType<HeadingBlock>().First();
        title.Position.Should().Be(new Position(0, new BoundingBox(72, 1.18 * 72, 4.37 * 72, 1.42 * 72)));
        document.Blocks.OfType<HeadingBlock>().Last().Position!.PageIndex.Should().Be(1);
    }

    [Fact]
    public void A_box__spans_the_corners_of_its_polygon() =>
        DocumentIntelligenceParser.Box([3, 1, 5, 1, 5, 4, 3, 4], 2).Should().Be(new BoundingBox(6, 2, 10, 8));

    private static string Text(Block block) => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        TableBlock table => table.Caption ?? string.Empty,
        _ => string.Empty,
    };
}

[Trait("Category", "Unit")]
public sealed class DocumentIntelligenceParserTests
{
    [Fact]
    public async Task Throttling__surfaces_as_a_throttled_error_with_the_wait()
    {
        var service = new RecordedService(SolutionRoot.Combine(Service.Root))
        {
            Override = _ =>
            {
                var refused = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("slow down") };
                refused.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return refused;
            },
        };

        var act = () => Service.ParseAsync(Service.Parser(service), [1, 2, 3]);

        (await act.Should().ThrowAsync<ThrottledPortException>()).Which.Message.Should().Contain("throttling");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(PermanentPortException))]
    public async Task A_refusal__has_the_kind_of_its_status(HttpStatusCode status, Type expected)
    {
        var service = new RecordedService(SolutionRoot.Combine(Service.Root)) { Override = _ => new HttpResponseMessage(status) { Content = new StringContent("no") } };

        var act = () => Service.ParseAsync(Service.Parser(service), [1, 2, 3]);

        (await act.Should().ThrowAsync<PortException>()).Which.Should().BeOfType(expected);
    }

    [Fact]
    public async Task The_key_and_the_model__go_with_the_request()
    {
        var service = new RecordedService(SolutionRoot.Combine(Service.Root));

        await Service.ParseAsync(Service.Parser(service), await File.ReadAllBytesAsync(SolutionRoot.Combine($"{Service.Root}/letter.pdf"), TestContext.Current.CancellationToken));

        var post = service.Requests[0];
        post.Headers.GetValues("Ocp-Apim-Subscription-Key").Single().Should().Be("test-key");
        post.RequestUri!.ToString().Should().Be("https://di.test/documentintelligence/documentModels/prebuilt-layout:analyze?api-version=2024-11-30");
    }

    [Fact]
    public async Task An_answer_without_an_operation__is_refused()
    {
        var service = new RecordedService(SolutionRoot.Combine(Service.Root)) { Override = request => request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Accepted) : null };

        var act = () => Service.ParseAsync(Service.Parser(service), [1]);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*no operation*");
    }

    [Fact]
    public async Task An_unreachable_service__is_transient_and_a_slow_one_times_out()
    {
        var unreachable = new RecordedService(SolutionRoot.Combine(Service.Root)) { Override = _ => throw new HttpRequestException("refused") };
        var slow = new RecordedService(SolutionRoot.Combine(Service.Root)) { Override = request => request.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"running"}""") } : null };
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(DocumentIntelligenceParser.ClientName).Returns(_ => new HttpClient(slow, disposeHandler: false));
        var parser = new DocumentIntelligenceParser(clients, new DocumentIntelligenceOptions { Endpoint = new Uri("https://di.test/"), PollInterval = TimeSpan.FromMilliseconds(1), Timeout = TimeSpan.FromSeconds(5) }, TimeProvider.System);

        await FluentActions.Awaiting(() => Service.ParseAsync(Service.Parser(unreachable), [1])).Should().ThrowAsync<TransientPortException>();
        await FluentActions.Awaiting(() => Service.ParseAsync(parser, [1])).Should().ThrowAsync<TimeoutPortException>();
    }

    [Fact]
    public void Without_an_endpoint__nothing_is_parsed() =>
        Service.Parser(new RecordedService(SolutionRoot.Combine(Service.Root)), new DocumentIntelligenceOptions()).CanParse(new SourceFileInfo("a.pdf", "pdf", 1), new ParserOptions()).Should().BeFalse();
}
