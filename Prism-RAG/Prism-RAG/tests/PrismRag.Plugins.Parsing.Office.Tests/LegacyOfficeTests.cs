using System.Net;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using NSubstitute;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.Plugins.Parsing.Office.Legacy;
using PrismRag.Testing.Plugins;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PrismRag.Plugins.Parsing.Office.Tests;

public sealed class LegacyOfficeFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new LegacyOfficeParser(new InMemoryBlobStore(), []);

    // On Windows "*.doc" also matches ".docx", so the extension is checked exactly.
    public override IReadOnlyList<ParserFixtureFile> Files { get; } =
        [.. new[] { "doc", "xls", "ppt" }.SelectMany(extension => ParserFixtureFile.In(Office.Root, "*." + extension).Where(file => Path.GetExtension(file.Path) == "." + extension))];

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } =
        [("doc", "not a compound file"u8.ToArray()), ("xls", "not a compound file"u8.ToArray()), ("ppt", "not a compound file"u8.ToArray()), ("doc", File.ReadAllBytes(SolutionRoot.Combine($"{Office.Root}/poi-sample.pptx")))];
}

[Trait("Category", "Conformance")]
public sealed class LegacyOfficeParserConformance(LegacyOfficeFixture fixture) : DocumentParserConformanceTests<LegacyOfficeFixture>(fixture), IClassFixture<LegacyOfficeFixture>;

[Trait("Category", "Unit")]
public sealed class LegacyOfficeParserTests
{
    private readonly InMemoryBlobStore _blobs = new();

    [Fact]
    public async Task A_word_document__gives_its_paragraphs_and_its_tables()
    {
        var paragraphs = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-lists-margins.doc");
        var table = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-table-merges.doc");

        paragraphs.Info.SourceFormat.Should().Be("doc");
        paragraphs.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().StartWith(["Left 0in. First +0in. Tab stops at 0.5in;"]);
        var cells = table.Blocks.OfType<TableBlock>().Single().Cells;
        cells.Where(cell => cell.Row == 1).Select(cell => cell.Text).Should().Equal("C", "D", "E", "F");
    }

    [Fact]
    public async Task A_word_document__gives_its_footnotes_under_a_heading()
    {
        var document = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-footnote.doc");

        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Contain("Footnotes");
    }

    [Fact]
    public async Task A_workbook__gives_a_heading_and_a_table_per_sheet()
    {
        var document = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-two-sheets.xls");

        document.Blocks.OfType<HeadingBlock>().Should().HaveCountGreaterThanOrEqualTo(2);
        document.Blocks.OfType<TableBlock>().Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_workbook_in_record_mode__gives_records()
    {
        var document = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-sample.xls", Office.Records);

        document.Blocks.OfType<RecordBlock>().Should().NotBeEmpty();
        document.Blocks.OfType<TableBlock>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_presentation__gives_one_section_per_slide_with_its_text()
    {
        var document = await Office.ParseFixtureAsync(new LegacyOfficeParser(_blobs, []), "poi-text-shapes.ppt");

        var headings = document.Blocks.OfType<HeadingBlock>().ToList();
        headings.Should().NotBeEmpty().And.OnlyContain(heading => heading.Level == 1 && heading.Text.StartsWith("Slide ", StringComparison.Ordinal));
        document.Info.PageCount.Should().Be(headings.Count);
        document.Blocks.OfType<ParagraphBlock>().Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_file_the_readers_cannot_read__goes_to_the_converter_when_there_is_one()
    {
        var converter = Substitute.For<IOfficeConverter>();
        converter.ConvertAsync(Arg.Any<ReadOnlyMemory<byte>>(), "doc", "docx", Arg.Any<CancellationToken>()).Returns(Word("Converted text"));
        using var content = new MemoryStream("Word 6 bytes"u8.ToArray());

        var document = await Office.ParseAsync(new LegacyOfficeParser(_blobs, [converter]), content, "doc");

        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Equal("Converted text");
        (document.Info.SourceFormat, document.Info.ParserId).Should().Be(("doc", "office.legacy"));
        document.Warnings.Should().ContainSingle(warning => warning.Code == LegacyOfficeParser.Converted);
    }

    [Fact]
    public async Task A_file_the_readers_cannot_read__fails_with_guidance_when_there_is_no_converter()
    {
        using var content = new MemoryStream("Word 6 bytes"u8.ToArray());

        var act = () => Office.ParseAsync(new LegacyOfficeParser(_blobs, []), content, "doc");

        (await act.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("Save it as .docx").And.Contain("ConverterEndpoint");
    }

    [Theory]
    [InlineData("doc", "docx")]
    [InlineData("xls", "xlsx")]
    [InlineData("ppt", "pptx")]
    public void OpenXml_format__of_each_legacy_format(string legacy, string openXml) => LegacyOfficeParser.OpenXmlFormat(legacy).Should().Be(openXml);

    [Fact]
    public void OpenXml_format__of_another_format_is_refused() =>
        FluentActions.Invoking(() => LegacyOfficeParser.OpenXmlFormat("rtf")).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void Descriptor__runs_in_the_parser_host() => new LegacyOfficeParser(_blobs, []).Descriptor.Isolation.Should().Be(IsolationMode.ParserHost);

    private static byte[] Word(string text)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            document.AddMainDocumentPart().Document = new W.Document(new W.Body(new W.Paragraph(new W.Run(new W.Text(text)))));
        }

        return stream.ToArray();
    }
}

[Trait("Category", "Unit")]
public sealed class WordBinaryReaderTests
{
    [Fact]
    public void Paragraphs__end_at_paragraph_marks_and_keep_field_results_without_codes()
    {
        var paragraphs = WordBinaryReader.Paragraphs("First\rSee \u0013 HYPERLINK \"https://example.org\" \u0014the site\u0015 now\r\r");

        paragraphs.Select(paragraph => paragraph.Text).Should().Equal("First", "See the site now");
    }

    [Fact]
    public void Cells__end_at_cell_marks_and_a_row_at_a_cell_mark_after_one()
    {
        var paragraphs = WordBinaryReader.Paragraphs("Before\rName\u0007Age\u0007\u0007Ada\u000736\u0007\u0007After\r");

        paragraphs.Select(paragraph => paragraph.IsRow ? string.Join('|', paragraph.Cells) : paragraph.Text).Should().Equal("Before", "Name|Age", "Ada|36", "After");
    }

    [Fact]
    public void Line_breaks_and_non_breaking_hyphens__become_a_space_and_a_hyphen()
    {
        WordBinaryReader.Paragraphs("one\u000Btwo\u001Ethree\u0001\r").Single().Text.Should().Be("one two-three");
    }

    [Fact]
    public void A_compound_file_without_a_word_stream__is_refused()
    {
        using var content = File.OpenRead(SolutionRoot.Combine($"{Office.Root}/poi-two-sheets.xls"));

        var act = () => WordBinaryReader.Read(content);

        act.Should().Throw<LegacyFormatException>().WithMessage("*no WordDocument stream*");
    }

    [Fact]
    public void Text__reads_eight_bit_and_sixteen_bit_pieces()
    {
        // Two pieces: "Hi" as 8-bit at byte 0 (fc 0 with the compressed bit, halved), "Yo" as 16-bit at byte 2.
        var word = new byte[] { (byte)'H', (byte)'i', (byte)'Y', 0, (byte)'o', 0 };
        var plc = new List<byte>();
        foreach (var cp in new[] { 0, 2, 4 })
        {
            plc.AddRange(BitConverter.GetBytes(cp));
        }

        plc.AddRange(Piece(0x40000000));
        plc.AddRange(Piece(2));
        var clx = new List<byte> { 0x02 };
        clx.AddRange(BitConverter.GetBytes(plc.Count));
        clx.AddRange(plc);

        WordBinaryReader.Text(word, clx.ToArray()).Should().Be("HiYo");

        static byte[] Piece(uint fc) => [0, 0, .. BitConverter.GetBytes(fc), 0, 0];
    }
}

[Trait("Category", "Unit")]
public sealed class RemoteOfficeConverterTests
{
    private static readonly OfficeParsingOptions _options = new() { ConverterEndpoint = new Uri("http://converter.test/convert"), ConverterTimeout = TimeSpan.FromSeconds(5) };

    [Fact]
    public async Task A_conversion__posts_the_file_with_the_target_format_and_returns_the_answer()
    {
        var handler = new Answering(HttpStatusCode.OK, "converted");

        var result = await Converter(handler).ConvertAsync("legacy"u8.ToArray(), "doc", "docx", TestContext.Current.CancellationToken);

        Encoding.UTF8.GetString(result).Should().Be("converted");
        handler.Request!.Method.Should().Be(HttpMethod.Post);
        handler.Request.RequestUri!.Query.Should().Be("?to=docx");
        handler.Body.Should().Contain("filename=source.doc").And.Contain("legacy");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.UnprocessableEntity, typeof(PermanentPortException))]
    public async Task A_failure__is_transient_for_the_server_and_permanent_for_a_refusal(HttpStatusCode status, Type expected)
    {
        var act = () => Converter(new Answering(status, "no")).ConvertAsync("legacy"u8.ToArray(), "xls", "xlsx", TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<PortException>()).Which.Should().BeOfType(expected);
    }

    [Fact]
    public async Task An_unreachable_converter__is_transient()
    {
        var act = () => Converter(new Answering(null, string.Empty)).ConvertAsync("legacy"u8.ToArray(), "ppt", "pptx", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TransientPortException>();
    }

    private static RemoteOfficeConverter Converter(HttpMessageHandler handler)
    {
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(RemoteOfficeConverter.ClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        return new RemoteOfficeConverter(clients, _options);
    }

    private sealed class Answering(HttpStatusCode? status, string answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            return status is { } code ? new HttpResponseMessage(code) { Content = new StringContent(answer) } : throw new HttpRequestException("Connection refused.");
        }
    }
}
