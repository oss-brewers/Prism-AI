using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Conformance;
using PrismRag.Plugins.Parsing.Office;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Parsing.Email.Tests;

/// <summary>The parsers a deployment would have, for the attachments: text, PDF in both modes, Word, and the email parsers themselves.</summary>
internal static class Mail
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Email.Tests/Fixtures";

    public static ServiceProvider Services(IBlobStore? blobs = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(blobs ?? new InMemoryBlobStore());
        services.AddSingleton<ILayoutAnalyzer>(new NoAnalyzer());
        services.AddSingleton<IDocumentParser, EmlParser>();
        services.AddSingleton<IDocumentParser, MsgParser>();
        services.AddSingleton<IDocumentParser, PlainTextParser>();
        services.AddSingleton<IDocumentParser, PdfLayoutParser>();
        services.AddSingleton<IDocumentParser, PdfTextParser>();
        services.AddSingleton<IDocumentParser, DocxParser>();
        return services.BuildServiceProvider();
    }

    public static T Parser<T>(ServiceProvider services)
        where T : IDocumentParser => services.GetServices<IDocumentParser>().OfType<T>().Single();

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, byte[] content, string extension)
    {
        using var stream = new MemoryStream(content);
        return await parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo($"mail.{extension}", extension, content.Length), Content = stream },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }

    public static Task<ParsedDocument> ParseAsync(IDocumentParser parser, string eml) => ParseAsync(parser, Encoding.UTF8.GetBytes(eml.ReplaceLineEndings("\r\n")), "eml");

    public static async Task<ParsedDocument> ParseFixtureAsync(IDocumentParser parser, string name) =>
        await ParseAsync(parser, await File.ReadAllBytesAsync(SolutionRoot.Combine($"{Root}/{name}"), TestContext.Current.CancellationToken), Path.GetExtension(name).TrimStart('.'));

    /// <summary>A message with one attachment, itself a message or a file.</summary>
    public static string Wrapping(string subject, string attachmentName, string attachmentType, string attachment) => $"""
        From: a@example.org
        Subject: {subject}
        MIME-Version: 1.0
        Content-Type: multipart/mixed; boundary="b-{subject.Length}"

        --b-{subject.Length}
        Content-Type: text/plain

        Body of {subject}.

        --b-{subject.Length}
        Content-Type: {attachmentType}; name="{attachmentName}"
        Content-Disposition: attachment; filename="{attachmentName}"

        {attachment}
        --b-{subject.Length}--
        """;

    // The layout mode is registered, as a deployment has it, but asks for isolation; an attachment never reaches it.
    private sealed class NoAnalyzer : ILayoutAnalyzer
    {
        public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "none", DisplayName = "None" };

        public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

public sealed class EmlFixture : DocumentParserFixture, IDisposable
{
    private readonly ServiceProvider _services = Mail.Services();

    public EmlFixture() => Parser = Mail.Parser<EmlParser>(_services);

    public override IDocumentParser Parser { get; }

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Mail.Root, "*.eml");

    public void Dispose() => _services.Dispose();
}

public sealed class MsgFixture : DocumentParserFixture, IDisposable
{
    private readonly ServiceProvider _services = Mail.Services();

    public MsgFixture() => Parser = Mail.Parser<MsgParser>(_services);

    public override IDocumentParser Parser { get; }

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Mail.Root, "*.msg");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("msg", "not an Outlook message"u8.ToArray())];

    public void Dispose() => _services.Dispose();
}

[Trait("Category", "Conformance")]
public sealed class EmlParserConformance(EmlFixture fixture) : DocumentParserConformanceTests<EmlFixture>(fixture), IClassFixture<EmlFixture>;

[Trait("Category", "Conformance")]
public sealed class MsgParserConformance(MsgFixture fixture) : DocumentParserConformanceTests<MsgFixture>(fixture), IClassFixture<MsgFixture>;

[Trait("Category", "Unit")]
public sealed class EmailParserTests : IDisposable
{
    private readonly InMemoryBlobStore _blobs = new();
    private readonly ServiceProvider _services;

    public EmailParserTests() => _services = Mail.Services(_blobs);

    private EmlParser Eml => Mail.Parser<EmlParser>(_services);

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task Headers__are_one_paragraph_of_metadata_under_the_subject()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "plain-text.eml");

        document.Blocks[0].Should().Be(new HeadingBlock(1, "Notes on the engine") { Order = 0 });
        document.Blocks[1].Should().BeOfType<ParagraphBlock>().Which.Text.Should().Be(
            "From: \"Ada Lovelace\" <ada@example.org>\nTo: \"Charles Babbage\" <charles@example.org>\nCc: \"Mary Somerville\" <mary@example.org>\nDate: 2026-11-03 09:15:00 +00:00");
        (document.Info.Title, document.Info.Author).Should().Be(("Notes on the engine", "\"Ada Lovelace\" <ada@example.org>"));
    }

    [Fact]
    public async Task The_html_body__is_preferred_to_the_plain_one_and_keeps_its_structure()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "html-with-inline-image.eml");

        document.Blocks.OfType<ParagraphBlock>().Should().NotContain(paragraph => paragraph.Text.Contains("PLAIN BODY", StringComparison.Ordinal));
        document.Blocks.OfType<ListItemBlock>().Select(item => item.Text).Should().Equal("Run the gate", "Tag the build");
        document.Blocks.OfType<TableBlock>().Should().ContainSingle();
    }

    [Fact]
    public async Task The_plain_body__is_used_when_there_is_no_html_one()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "plain-text.eml");

        document.Blocks.OfType<ParagraphBlock>().Skip(1).Select(paragraph => paragraph.Text).Should().StartWith(["Dear Charles,", "The second table of the engine's notes is ready for review.\nIt lists the Bernoulli numbers to the eighth."]);
    }

    [Fact]
    public async Task Inline_images__are_stored_as_images()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "html-with-inline-image.eml");

        var figure = document.Blocks.OfType<FigureBlock>().Single();
        var image = document.Images.Single();
        (image.Id, image.MediaType).Should().Be((figure.ImageId, "image/png"));
        (await _blobs.HeadAsync(image.Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
        document.Blocks.OfType<HeadingBlock>().Should().NotContain(heading => heading.Text.StartsWith("Attachment", StringComparison.Ordinal), "an inline image is not an attachment");
    }

    [Fact]
    public async Task A_pdf_attachment__is_parsed_and_nested_under_its_heading()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "pdf-attachment.eml");

        var heading = document.Blocks.OfType<HeadingBlock>().Single(block => block.Text == "Attachment: report.pdf");
        heading.Level.Should().Be(2);
        document.Blocks.Where(block => block.Order > heading.Order).OfType<ParagraphBlock>().Should().NotBeEmpty("the PDF's text follows its heading");
        document.Blocks.Should().OnlyContain(block => block.Position == null, "the attachment's pages are not the message's");
    }

    [Fact]
    public async Task An_attachment_no_parser_reads__is_skipped_with_a_warning()
    {
        var document = await Mail.ParseFixtureAsync(Eml, "pdf-attachment.eml");

        document.Warnings.Should().ContainSingle(warning => warning.Code == EmailParserBase.AttachmentSkipped && warning.Message.Contains("data.bin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_attachment_whose_parser_asks_for_isolation__is_skipped_with_a_warning()
    {
        using var services = new ServiceCollection().AddSingleton<IBlobStore>(_blobs).AddSingleton<IDocumentParser, EmlParser>().AddSingleton<IDocumentParser, LegacyOfficeParser>().AddSingleton<IEnumerable<IOfficeConverter>>([]).BuildServiceProvider();

        var document = await Mail.ParseAsync(Mail.Parser<EmlParser>(services), Mail.Wrapping("Legacy", "old.doc", "application/msword", "AAEC"));

        document.Warnings.Should().ContainSingle(warning => warning.Message.Contains("isolation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Attached_messages__are_followed_three_levels_deep_and_no_further()
    {
        var innermost = Mail.Wrapping("Level four", "note.txt", "text/plain", "Deepest text");
        var third = Mail.Wrapping("Level three", "four.eml", "message/rfc822", innermost);
        var second = Mail.Wrapping("Level two", "three.eml", "message/rfc822", third);
        var top = Mail.Wrapping("Level one", "two.eml", "message/rfc822", second);

        var document = await Mail.ParseAsync(Eml, top);

        document.Blocks.OfType<HeadingBlock>().Where(heading => !heading.Text.StartsWith("Attachment", StringComparison.Ordinal)).Select(heading => heading.Text).Should().Equal("Level one", "Level two", "Level three");
        document.Warnings.Should().ContainSingle(warning => warning.Code == EmailParserBase.AttachmentSkipped && warning.Message.Contains("four.eml", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_attached_eml_file__given_as_a_file_goes_through_the_email_parser_and_counts_towards_the_depth()
    {
        var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes(Mail.Wrapping("Inner", "note.txt", "text/plain", "Inner text").ReplaceLineEndings("\r\n")));
        var outer = Mail.Wrapping("Outer", "inner.eml", "application/octet-stream", inner).Replace("Content-Disposition: attachment; filename=\"inner.eml\"", "Content-Disposition: attachment; filename=\"inner.eml\"\nContent-Transfer-Encoding: base64", StringComparison.Ordinal);

        var document = await Mail.ParseAsync(Eml, outer);

        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Contain(["Attachment: inner.eml", "Inner", "Attachment: note.txt"]);
        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Contain("Inner text");
    }

    [Fact]
    public async Task Malformed_mime__is_tolerated()
    {
        var document = await Mail.ParseAsync(Eml, """
            From: broken
            Subject: Broken boundary
            Content-Type: multipart/mixed; boundary="never-closed"

            --never-closed
            Content-Type: text/plain

            Text that survives.
            """);

        document.Blocks.OfType<HeadingBlock>().First().Text.Should().Be("Broken boundary");
        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Contain("Text that survives.");
    }

    [Fact]
    public async Task A_message_without_a_subject__is_headed_as_such()
    {
        var document = await Mail.ParseAsync(Eml, "From: a@example.org\n\nJust a line.\n");

        document.Blocks[0].Should().BeOfType<HeadingBlock>().Which.Text.Should().Be("(no subject)");
        document.Info.Title.Should().BeNull();
    }

    [Fact]
    public async Task An_empty_file__is_refused()
    {
        var act = () => Mail.ParseAsync(Eml, Array.Empty<byte>(), "eml");

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task An_outlook_message_with_a_pdf__yields_its_body_and_the_attachment()
    {
        var document = await Mail.ParseFixtureAsync(Mail.Parser<MsgParser>(_services), "poi-attachment-pdf.msg");

        document.Blocks.OfType<HeadingBlock>().Should().Contain(heading => heading.Text.StartsWith("Attachment: ", StringComparison.Ordinal) && heading.Text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        document.Blocks[1].Should().BeOfType<ParagraphBlock>().Which.Text.Should().StartWith("From: ");
    }

    [Fact]
    public void Headers__leave_out_those_the_message_lacks() =>
        EmailParserBase.Headers(new EmailMessage { From = "a@example.org", Date = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)) })
            .Should().Be("From: a@example.org\nDate: 2026-01-02 03:04:05 +01:00");
}
