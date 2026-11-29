using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking.Tests;

internal static class Templates
{
    public static RecordBlock Row(int row, params (string Key, string? Value)[] fields) => new(fields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal), row) { Order = 0 };

    public static TableBlock Table(bool header, params string[][] rows) => new(
        "<table></table>",
        [.. rows.SelectMany((cells, row) => cells.Select((text, column) => new TableCell(row, column, text, IsHeader: header && row == 0)))])
    { Order = 0 };

    public static async Task<IReadOnlyList<Chunk>> ChunkAsync(IChunker chunker, ParsedDocument document, string? settings = null, int? limit = null) =>
        await Samples.ChunkAsync(chunker, document, Samples.Options(settings, limit));

    public static IEnumerable<string> Warnings(Chunk chunk) => chunk.Fields.TryGetValue("warnings", out var value) && value is IEnumerable<string> codes ? codes : [];
}

[Trait("Category", "Unit")]
public sealed class QaChunkerTests
{
    [Fact]
    public async Task Spreadsheet_rows__give_one_pair_each__the_question_from_the_first_column()
    {
        var document = Titles.Document(Templates.Row(0, ("Question", "Why?"), ("Answer", "Because.")), Templates.Row(1, ("Question", "How?"), ("Answer", "Carefully."), ("Notes", "ignored")));

        var chunks = await Templates.ChunkAsync(new QaChunker(), document);

        chunks.Select(chunk => chunk.Text).Should().Equal("Question: Why?\nAnswer: Because.", "Question: How?\nAnswer: Carefully.");
        chunks.Should().OnlyContain(chunk => chunk.Kind == ChunkKind.QuestionAnswer);
    }

    [Fact]
    public async Task A_table_of_a_document_without_headings__gives_a_pair_per_row_below_its_header()
    {
        var document = Titles.Document(Templates.Table(true, ["Question", "Answer"], ["Why?", "Because."], ["How?", "Carefully."]));

        var chunks = await Templates.ChunkAsync(new QaChunker(), document);

        chunks.Select(chunk => chunk.Text).Should().Equal("Question: Why?\nAnswer: Because.", "Question: How?\nAnswer: Carefully.");
    }

    [Fact]
    public async Task Delimited_text__gives_a_pair_per_line__and_a_line_without_the_delimiter_goes_on_the_answer()
    {
        var document = Titles.Document(Titles.P("Opens?\tAt eight.\nCloses?\tAt six,\nor at five on Fridays."), Titles.P("Parking?;Behind the building."));

        var tabs = await Templates.ChunkAsync(new QaChunker(), document);
        var semicolons = await Templates.ChunkAsync(new QaChunker(), document, """{"qaDelimiter":";"}""");

        tabs.Select(chunk => chunk.Text).Should().Equal("Question: Opens?\nAnswer: At eight.", "Question: Closes?\nAnswer: At six,\nor at five on Fridays.\nParking?;Behind the building.");
        semicolons.Select(chunk => chunk.Text).Should().Equal("Question: Parking?\nAnswer: Behind the building.");
    }

    [Fact]
    public async Task Heading_mode__takes_a_heading_as_the_question_and_what_follows_as_its_answer()
    {
        var document = Titles.Document(Titles.H(1, "Delivery"), Titles.H(2, "How long?"), Titles.P("Three days."), Titles.P("Or one, express."), Titles.H(2, "Abroad?"), Titles.P("Within the Union."));

        var chunks = await Templates.ChunkAsync(new QaChunker(), document);

        chunks.Select(chunk => chunk.Text).Should().Equal("Question: How long?\nAnswer: Three days.\nOr one, express.", "Question: Abroad?\nAnswer: Within the Union.");
        chunks[0].HeadingPath.Should().Equal("Delivery");
    }

    [Fact]
    public async Task A_question_without_an_answer__is_left_out__and_the_next_chunk_warns_of_it()
    {
        var document = Titles.Document(Templates.Row(0, ("Q", "First?"), ("A", "")), Templates.Row(1, ("Q", "Second?"), ("A", "Yes.")), Templates.Row(2, ("Q", "Third?"), ("A", null)), Templates.Row(3, ("Q", ""), ("A", "No question.")));

        var chunks = await Templates.ChunkAsync(new QaChunker(), document);

        chunks.Should().ContainSingle().Which.Text.Should().Be("Question: Second?\nAnswer: Yes.");
        Templates.Warnings(chunks[0]).Should().Equal(QaChunker.EmptyAnswer, QaChunker.EmptyAnswer);
    }

    [Fact]
    public async Task The_question__is_also_written_to_the_questions_field__and_a_pair_too_large_is_searched_by_its_start()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("word", 40));
        var document = Titles.Document(Templates.Row(0, ("Q", "What?"), ("A", long_)));

        var chunk = (await Templates.ChunkAsync(new QaChunker(), document, limit: 10)).Single();

        chunk.Fields["questions"].Should().BeEquivalentTo(new[] { "What?" });
        Samples.Words(chunk.IndexText!).Should().Be(10);
        Templates.Warnings(chunk).Should().Equal(OneChunker.Truncated);
    }
}

[Trait("Category", "Unit")]
public sealed class TableRowChunkerTests
{
    private static readonly ParsedDocument _products = Titles.Document(
        Templates.Row(0, ("Id", "7"), ("Name", "Lamp"), ("Price", "24.50"), ("Added", "2026-03-01"), ("Stock", "yes")),
        Templates.Row(1, ("Id", "8"), ("Name", "Chair"), ("Price", "149"), ("Added", "2026-03-04"), ("Stock", "no")));

    private static IReadOnlyDictionary<string, object?> Metadata(Chunk chunk) => (IReadOnlyDictionary<string, object?>)chunk.Fields["metadata"]!;

    [Fact]
    public async Task Auto__puts_every_column_in_the_text_and_in_the_metadata_typed()
    {
        var chunks = await Templates.ChunkAsync(new TableRowChunker(), _products);

        chunks.Should().HaveCount(2).And.OnlyContain(chunk => chunk.Kind == ChunkKind.Record);
        chunks[0].Text.Should().Be("Id: 7\nName: Lamp\nPrice: 24.50\nAdded: 2026-03-01\nStock: yes");
        Metadata(chunks[0]).Should().BeEquivalentTo(new Dictionary<string, object?> { ["Id"] = 7L, ["Name"] = "Lamp", ["Price"] = 24.5, ["Added"] = "2026-03-01", ["Stock"] = true });
        chunks[1].Fields["rowIndex"].Should().Be(1);
        ((IReadOnlyDictionary<string, object?>)chunks[1].Fields["record"]!)["Price"].Should().Be(149.0);
    }

    [Fact]
    public async Task An_indexing_column__is_absent_from_the_metadata__a_metadata_column_from_the_text__and_both_is_in_both()
    {
        var chunks = await Templates.ChunkAsync(new TableRowChunker(), _products, """{"columnRoles":{"name":"indexing","Price":"metadata","Id":"both","Added":"metadata","Stock":"metadata"}}""");

        chunks[0].Text.Should().Be("Id: 7\nName: Lamp");
        Metadata(chunks[0]).Keys.Should().BeEquivalentTo("Id", "Price", "Added", "Stock");
        Metadata(chunks[0])["Price"].Should().Be(24.5);
        ((IReadOnlyDictionary<string, object?>)chunks[0].Fields["record"]!).Keys.Should().HaveCount(5, "the projection keeps every column");
    }

    [Fact]
    public async Task A_row_of_metadata_only__is_named_by_its_place__and_an_unknown_role_fails_for_good()
    {
        var chunks = await Templates.ChunkAsync(new TableRowChunker(), _products, """{"columnRoles":{"Id":"metadata","Name":"metadata","Price":"metadata","Added":"metadata","Stock":"metadata"}}""");
        var act = () => Templates.ChunkAsync(new TableRowChunker(), _products, """{"columnRoles":{"Id":"filter"}}""");

        chunks.Select(chunk => chunk.Text).Should().Equal("Row 1", "Row 2");
        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*'filter'*");
    }

    [Theory]
    [InlineData(new[] { "1", "-20", "" }, ColumnType.WholeNumber)]
    [InlineData(new[] { "1.5", "2", "3e2" }, ColumnType.DecimalNumber)]
    [InlineData(new[] { "2026-03-01", "2026-03-04T10:30:00" }, ColumnType.Date)]
    [InlineData(new[] { "true", "No", "YES" }, ColumnType.Boolean)]
    [InlineData(new[] { "1", "two" }, ColumnType.Text)]
    [InlineData(new string[0], ColumnType.Text)]
    public void The_type_of_a_column__is_the_first_every_value_reads_as(string[] values, ColumnType type)
    {
        ColumnTypeInference.Infer(values).Should().Be(type);
    }

    [Fact]
    public void A_value__converts_to_its_type__or_to_nothing()
    {
        ColumnTypeInference.Convert("2026-03-04T10:30:00", ColumnType.Date).Should().Be("2026-03-04T10:30:00Z");
        ColumnTypeInference.Convert("x", ColumnType.WholeNumber).Should().BeNull();
        ColumnTypeInference.Convert(" text ", ColumnType.Text).Should().Be("text");
        ColumnTypeInference.Convert("  ", ColumnType.Text).Should().BeNull();
        ColumnTypeInference.Name(ColumnType.DecimalNumber).Should().Be("decimal");
    }

    [Fact]
    public async Task A_table__is_read_below_its_header__marked_or_detected__and_one_without_gets_column_numbers()
    {
        var marked = Titles.Document(Templates.Table(true, ["Branch", "Opens"], ["Leeds", "08:00"]));
        var detected = Titles.Document(Templates.Table(false, ["Country", "People"], ["France", "68"], ["Spain", "48"]));
        var none = Titles.Document(Templates.Table(false, ["1", "2"], ["3", "4"]));

        (await Templates.ChunkAsync(new TableRowChunker(), marked)).Select(chunk => chunk.Text).Should().Equal("Branch: Leeds\nOpens: 08:00");
        (await Templates.ChunkAsync(new TableRowChunker(), detected)).Select(chunk => chunk.Text).Should().Equal("Country: France\nPeople: 68", "Country: Spain\nPeople: 48");
        (await Templates.ChunkAsync(new TableRowChunker(), none)).Select(chunk => chunk.Text).Should().Equal("Column 1: 1\nColumn 2: 2", "Column 1: 3\nColumn 2: 4");
    }
}

[Trait("Category", "Unit")]
public sealed class PaperChunkerTests
{
    [Fact]
    public async Task The_title_authors_and_abstract__are_one_chunk()
    {
        var document = Titles.Document(Titles.H(1, "Sparse retrieval"), Titles.P("Ada Lovelace"), Titles.H(2, "Abstract"), Titles.P("We study sparse retrieval."), Titles.H(2, "1 Introduction"), Titles.P("Retrieval trades quality against cost."));

        var chunks = await Templates.ChunkAsync(new PaperChunker(), document);

        chunks[0].Text.Should().Be("Sparse retrieval\nAda Lovelace\nAbstract\nWe study sparse retrieval.");
        chunks[1].Text.Should().Be("1 Introduction\nRetrieval trades quality against cost.");
        PaperChunker.FrontMatterLength(document.Blocks).Should().Be(4);
    }

    [Fact]
    public async Task An_abstract_paragraph__ends_the_front_matter__and_without_one__the_second_heading_does()
    {
        var paragraph = Titles.Document(Titles.P("Citation accuracy"), Titles.P("Abstract — We measure citations."), Titles.H(1, "Introduction"), Titles.P("Readers check claims."));
        var none = Titles.Document(Titles.H(1, "Notes"), Titles.P("Edsger Dijkstra"), Titles.H(1, "Sizes"), Titles.P("Small chunks match."));

        PaperChunker.FrontMatterLength(paragraph.Blocks).Should().Be(2);
        PaperChunker.FrontMatterLength(none.Blocks).Should().Be(2);
        PaperChunker.FrontMatterLength(Titles.Document(Titles.P("Only text.")).Blocks).Should().Be(0);
        PaperChunker.FrontMatterLength(Titles.Document(Titles.P("Lead."), Titles.H(1, "Only heading"), Titles.P("Body.")).Blocks).Should().Be(1);
        PaperChunker.FrontMatterLength(Titles.Document(Titles.H(1, "Only heading"), Titles.P("Body.")).Blocks).Should().Be(2);
        (await Templates.ChunkAsync(new PaperChunker(), paragraph)).Select(chunk => chunk.Text).Should().Equal("Citation accuracy\nAbstract — We measure citations.", "Introduction\nReaders check claims.");
    }

    [Fact]
    public async Task The_sections__are_chunked_by_their_headings__and_the_references_are_of_low_priority()
    {
        var document = Titles.Document(Titles.H(1, "Paper"), Titles.P("Author"), Titles.H(1, "Method"), Titles.P("Expand passages."), Titles.H(1, "2 References"), Titles.P("[1] Robertson."), Titles.P("[2] Formal."));

        var chunks = await Templates.ChunkAsync(new PaperChunker(), document);

        chunks.Select(chunk => chunk.HeadingPath.Count == 0 ? null : chunk.HeadingPath[^1]).Should().Equal(null, "Method", "2 References");
        chunks[2].Fields["priority"].Should().Be(PaperChunker.ReferencePriority);
        chunks.Take(2).Should().OnlyContain(chunk => !chunk.Fields.ContainsKey("priority"));
        PaperChunker.IsReferences("Bibliography").Should().BeTrue();
        PaperChunker.IsReferences("Referenced work").Should().BeFalse();
        chunks.Select(chunk => chunk.Ordinal).Should().Equal(0, 1, 2);
    }
}

[Trait("Category", "Unit")]
public sealed class BookChunkerTests
{
    [Fact]
    public async Task Chapters_written_as_paragraphs__are_found__and_each_is_a_chunk()
    {
        var body = string.Join(' ', Enumerable.Repeat("word", 40));
        var document = Titles.Document(Titles.P("Chapter 1 Arrival"), Titles.P(body), Titles.P("Chapter 2 Civil"), Titles.P(body), Titles.P("Chapter 3 Return"), Titles.P(body));
        var small = Titles.Document(Titles.P("Chapter 1 Arrival"), Titles.P("Late."), Titles.P("Chapter 2 Civil"), Titles.P("Left."), Titles.P("Chapter 3 Return"), Titles.P("Back."));

        var chunks = await Templates.ChunkAsync(new BookChunker(), document, """{"chunkSize":64}""");
        var merged = await Templates.ChunkAsync(new BookChunker(), small, """{"chunkSize":64}""");

        chunks.Select(chunk => chunk.HeadingPath.Single()).Should().Equal("Chapter 1 Arrival", "Chapter 2 Civil", "Chapter 3 Return");
        merged.Should().ContainSingle("small chapters are merged within the chunk size, as group mode does").Which.Text.Should().Contain("Chapter 2 Civil");
    }

    [Fact]
    public void The_contents__are_removed__as_entries_after_a_contents_heading()
    {
        var document = Titles.Document(Titles.H(1, "Voyage"), Titles.H(2, "Contents"), Titles.P("Chapter 1 The harbour ........ 3\nChapter 2 The storm … 9"), Titles.P("Epilogue 12"), Titles.H(2, "Chapter 1 The harbour"), Titles.P("The ship left at dawn."));
        var table = Titles.Document(Titles.P("Table of contents"), Templates.Table(false, ["One", "1"]), Titles.P("Text."));

        BookChunker.RemoveContents(document).Blocks.Select(block => block.Order).Should().Equal(0, 4, 5);
        BookChunker.RemoveContents(table).Blocks.Should().ContainSingle(block => block is ParagraphBlock).Which.Should().Be(table.Blocks[2]);
        BookChunker.RemoveContents(Titles.Document(Titles.H(1, "Contents"), Titles.P("Not an entry at all."))).Blocks.Should().HaveCount(2, "a heading without entries is kept");
        BookChunker.RemoveContents(Titles.Document(Titles.P("Plain."))).Blocks.Should().HaveCount(1);
    }
}

[Trait("Category", "Unit")]
public sealed class LawsChunkerTests
{
    [Fact]
    public async Task Each_article__is_a_chunk__with_its_full_path_before_its_text()
    {
        var document = Titles.Document(Titles.P("Chapter 1 General"), Titles.P("Article 1 Subject"), Titles.P("This law protects data."), Titles.P("Article 2 Scope"), Titles.P("It applies to automated processing."), Titles.P("Chapter 2 Principles"), Titles.P("Article 3 Lawfulness"), Titles.P("Processing needs a legal basis."));

        var chunks = await Templates.ChunkAsync(new LawsChunker(), document);

        chunks.Select(chunk => chunk.Text).Should().Equal(
            "Chapter 1 General > Article 1 Subject\nThis law protects data.",
            "Chapter 1 General > Article 2 Scope\nIt applies to automated processing.",
            "Chapter 2 Principles > Article 3 Lawfulness\nProcessing needs a legal basis.");
    }

    [Fact]
    public async Task Articles_in_German_and_Chinese__are_found_by_the_structure_rules()
    {
        var german = Titles.Document(Titles.P("Kapitel 1 Allgemeines"), Titles.P("Artikel 1 Zweck"), Titles.P("Das Gesetz regelt Daten."), Titles.P("Artikel 2 Begriffe"), Titles.P("Daten sind Angaben."));
        var chinese = Titles.Document(Titles.P("第一章 总则"), Titles.P("第一条 为了保护个人信息权益。"), Titles.P("第二条 个人信息受法律保护。"));

        (await Templates.ChunkAsync(new LawsChunker(), german)).Select(chunk => string.Join(" > ", chunk.HeadingPath)).Should().Equal("Kapitel 1 Allgemeines > Artikel 1 Zweck", "Kapitel 1 Allgemeines > Artikel 2 Begriffe");
        (await Templates.ChunkAsync(new LawsChunker(), chinese)).Select(chunk => chunk.HeadingPath[^1]).Should().Equal("第一条 为了保护个人信息权益。", "第二条 个人信息受法律保护。");
    }
}

[Trait("Category", "Unit")]
public sealed class ManualChunkerTests
{
    [Fact]
    public async Task Tables_and_figures__stay_with_their_section__in_its_order()
    {
        var body = string.Join(' ', Enumerable.Repeat("word", 40));
        var document = Titles.Document(Titles.H(1, "Manual"), Titles.H(2, "Setup"), Titles.P(body), Templates.Table(true, ["Light", "Meaning"], ["Green", "Ready"]), Titles.H(2, "Care"), Titles.P(body), new FigureBlock("img-1", "The head") { Order = 0 });

        var chunks = await Templates.ChunkAsync(new ManualChunker(), document, """{"chunkSize":64}""");

        chunks.Select(chunk => (chunk.Kind, string.Join('/', chunk.HeadingPath))).Should().Equal(
            (ChunkKind.Text, "Manual"), (ChunkKind.Text, "Manual/Setup"), (ChunkKind.Table, "Manual/Setup"), (ChunkKind.Text, "Manual/Care"), (ChunkKind.Figure, "Manual/Care"));
    }
}

[Trait("Category", "Unit")]
public sealed class PresentationChunkerTests
{
    [Fact]
    public async Task Each_slide__is_one_chunk_with_its_picture__and_each_page_of_a_paged_document__is_one()
    {
        var slides = Titles.Document(Titles.H(1, "Slide 1: Results"), Titles.P("Revenue grew."), new FigureBlock("img-1", "Chart") { Order = 0 }, Titles.H(1, "Slide 2"), Titles.H(1, "Slide 3: Next"), Templates.Table(true, ["Plan", "Price"], ["Pro", "25"]));
        var box = new BoundingBox(0, 0, 10, 10);
        var pages = Titles.Document(new ParagraphBlock("Roadmap") { Order = 0, Position = new Position(0, box) }, new ParagraphBlock("Search") { Order = 0, Position = new Position(1, box) }, new ParagraphBlock("Hybrid") { Order = 0, Position = new Position(1, box) });

        var fromSlides = await Templates.ChunkAsync(new PresentationChunker(), slides);
        var fromPages = await Templates.ChunkAsync(new PresentationChunker(), pages);

        fromSlides.Select(chunk => chunk.Text).Should().Equal("Slide 1: Results\nRevenue grew.\nChart", "Slide 2", "Slide 3: Next\nPlan\tPrice\nPro\t25");
        fromSlides.Should().OnlyContain(chunk => chunk.Kind == ChunkKind.Slide);
        fromSlides[0].ImageId.Should().Be("img-1");
        fromSlides.Select(chunk => chunk.Pages.Single()).Should().Equal(1, 2, 3);
        fromSlides[0].HeadingPath.Should().Equal("Slide 1: Results");
        fromPages.Select(chunk => (chunk.Text, chunk.Pages.Single())).Should().Equal(("Roadmap", 1), ("Search\nHybrid", 2));
    }

    [Fact]
    public async Task A_slide_with_only_a_picture__is_named_by_its_number__and_a_slide_too_large_is_searched_by_its_start()
    {
        var picture = Titles.Document(new FigureBlock("img-9") { Order = 0 });
        var large = Titles.Document(Titles.H(1, "Slide 1"), Titles.P(string.Join(' ', Enumerable.Repeat("word", 30))));

        (await Templates.ChunkAsync(new PresentationChunker(), picture)).Single().Text.Should().Be("Slide 1");
        var chunk = (await Templates.ChunkAsync(new PresentationChunker(), large, limit: 10)).Single();
        Templates.Warnings(chunk).Should().Equal(OneChunker.Truncated);
        (await Templates.ChunkAsync(new PresentationChunker(), Titles.Document())).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class PictureChunkerTests
{
    [Fact]
    public async Task Each_image__is_one_chunk_of_its_text__with_the_text_around_it__and_one_without_text_is_none()
    {
        var document = Titles.Document(Titles.P("Two diagrams."), new FigureBlock("img-1", "Architecture", OcrText: "API Worker") { Order = 0 }, Titles.P("The worker runs pipelines."), new FigureBlock("img-2") { Order = 0 }, new FigureBlock("img-3", Description: "A map.") { Order = 0 });

        var chunks = await Templates.ChunkAsync(new PictureChunker(), document);

        chunks.Select(chunk => (chunk.ImageId, chunk.Text)).Should().Equal(("img-1", "Architecture\nAPI Worker\nTwo diagrams.\nThe worker runs pipelines."), ("img-3", "A map."));
        chunks.Should().OnlyContain(chunk => chunk.Kind == ChunkKind.Figure);
    }
}

[Trait("Category", "Unit")]
public sealed class AudioChunkerTests
{
    [Fact]
    public async Task Transcript_chunks__keep_the_time_they_start_and_end_at()
    {
        var document = Titles.Document(
            new MediaSegmentBlock(TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(4), "Alice", "Welcome to the meeting.") { Order = 0 },
            new MediaSegmentBlock(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9), null, "The release is on schedule.") { Order = 0 },
            new MediaSegmentBlock(TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(15.5), null, "The office opens in May.") { Order = 0 },
            Titles.P("Not part of the transcript."));

        var chunks = await Templates.ChunkAsync(new AudioChunker(), document, """{"chunkSize":64,"delimiters":"\n"}""");
        var small = await Templates.ChunkAsync(new AudioChunker(), document, """{"chunkSize":64,"delimiters":"\n"}""", limit: 6);

        chunks.Should().ContainSingle().Which.Text.Should().Be("Alice: Welcome to the meeting.\nThe release is on schedule.\nThe office opens in May.");
        chunks[0].Fields[AudioChunker.StartField].Should().Be(0.0);
        chunks[0].Fields[AudioChunker.EndField].Should().Be(15.5);
        small.Select(chunk => ((double)chunk.Fields["start"]!, (double)chunk.Fields["end"]!)).Should().Equal((0.0, 4.0), (4.0, 9.0), (9.0, 15.5));
    }
}

[Trait("Category", "Unit")]
public sealed class EmailChunkerTests
{
    [Fact]
    public async Task The_headers__are_a_chunk__the_body_follows__and_an_attachment_is_chunked_under_the_subject()
    {
        var document = Titles.Document(
            Titles.H(1, "Contract for review"),
            Titles.P("From: Grace\nTo: Legal"),
            Titles.P("Please review the contract."),
            Titles.H(2, "Attachment: contract.docx"),
            Titles.P("The supplier provides support."));

        var chunks = await Templates.ChunkAsync(new EmailChunker(), document);

        chunks.Select(chunk => (chunk.Text, (string)chunk.Fields["emailPart"]!)).Should().Equal(
            ("Contract for review\nFrom: Grace\nTo: Legal", "header"),
            ("Please review the contract.", "body"),
            ("Attachment: contract.docx\nThe supplier provides support.", "attachment"));
        chunks[1].HeadingPath.Should().Equal("Contract for review");
        chunks[2].HeadingPath.Should().Equal("Contract for review", "Attachment: contract.docx");
        chunks[2].IndexText.Should().StartWith("Contract for review\nAttachment: contract.docx");
        chunks[1].IndexText.Should().BeNull();
        chunks.Select(chunk => chunk.Ordinal).Should().Equal(0, 1, 2);
    }

    [Fact]
    public async Task A_message_without_a_subject_heading__is_chunked_as_its_body()
    {
        var chunks = await Templates.ChunkAsync(new EmailChunker(), Titles.Document(Titles.P("Just text.")));

        chunks.Should().ContainSingle().Which.Fields["emailPart"].Should().Be("body");
    }
}

[Trait("Category", "Unit")]
public sealed class ChunkSequenceTests
{
    [Fact]
    public void Chunks_of_parts__are_numbered_again__and_a_child_follows_its_parent_under_its_new_id()
    {
        var document = DocumentId.New();
        var sequence = new ChunkSequence(document);
        var parent = new Chunk { Id = "p", Kind = ChunkKind.Text, Ordinal = 0, Text = "Parent." };
        var child = new Chunk { Id = "c", Kind = ChunkKind.Child, Ordinal = 1, Text = "Child.", ParentId = "p" };

        sequence.Add(new Chunk { Id = "x", Kind = ChunkKind.Text, Ordinal = 0, Text = "First." });
        var added = sequence.Add(parent, ["Subject"]);
        var kid = sequence.Add(child);

        added.Ordinal.Should().Be(1);
        added.Id.Should().Be(Chunk.ComputeId(document, ChunkKind.Text, 1, "Parent."));
        added.HeadingPath.Should().Equal("Subject");
        kid.ParentId.Should().Be(added.Id);
        sequence.Next.Should().Be(3);
    }

    [Fact]
    public void Merged_settings__keep_what_is_given__and_overridden_ones_take_the_values()
    {
        var given = JsonDocument.Parse("""{"level":3,"chunkSize":64}""").RootElement;

        var merged = TemplateSettings.Merge(given, new Dictionary<string, object?> { ["level"] = 1, ["mode"] = "group" });
        var overridden = TemplateSettings.Override(given, new Dictionary<string, object?> { ["level"] = 1 });

        merged.GetProperty("level").GetInt32().Should().Be(3);
        merged.GetProperty("mode").GetString().Should().Be("group");
        overridden.GetProperty("level").GetInt32().Should().Be(1);
        TemplateSettings.Text(given, "mode", "hierarchy").Should().Be("hierarchy");
        TemplateSettings.Text(null, "mode").Should().BeNull();
    }
}

/// <summary>The three parsed documents of each template, chunked by its chunker with the template's settings, compared with their golden chunk files.</summary>
[Trait("Category", "Unit")]
public sealed class TemplateGoldenTests
{
    public const string Root = "tests/PrismRag.Plugins.Chunking.Tests/Fixtures";
    private static readonly DocumentId _document = DocumentId.Parse("doc_0000000000000000000000000000c0de");
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    /// <summary>The chunker of each template, as the built-in pipelines name it.</summary>
    public static IReadOnlyDictionary<string, IChunker> Chunkers { get; } = new Dictionary<string, IChunker>(StringComparer.Ordinal)
    {
        ["general"] = new TokenChunker(),
        ["one"] = new OneChunker(),
        ["qa"] = new QaChunker(),
        ["table"] = new TableRowChunker(),
        ["manual"] = new ManualChunker(),
        ["paper"] = new PaperChunker(),
        ["book"] = new BookChunker(),
        ["laws"] = new LawsChunker(),
        ["presentation"] = new PresentationChunker(),
        ["picture"] = new PictureChunker(),
        ["audio"] = new AudioChunker(),
        ["email"] = new EmailChunker(),
    };

    // A dataset's defaults: 512 tokens, no overlap, the default delimiters.
    private const string Settings = """{"chunkSize":512,"overlapPercent":0}""";

    /// <summary>The parsed documents of a template: its own folder's, or for general and one, the token chunker's three.</summary>
    public static IReadOnlyList<string> Documents(string template)
    {
        var folder = template is "general" or "one" ? Root : $"{Root}/Templates/{template}";
        return [.. Directory.GetFiles(SolutionRoot.Combine(folder), "*.parsed.json").Order(StringComparer.Ordinal)];
    }

    public static TheoryData<string, string> Fixtures
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var template in Chunkers.Keys.Order(StringComparer.Ordinal))
            {
                foreach (var path in Documents(template))
                {
                    data.Add(template, Path.GetFileName(path));
                }
            }

            return data;
        }
    }

    [Fact]
    public void Every_template__has_three_documents()
    {
        Chunkers.Keys.Should().OnlyContain(template => Documents(template).Count == 3);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_document_of_each_template__gives_its_golden_chunks(string template, string fixture)
    {
        var path = Documents(template).Single(candidate => Path.GetFileName(candidate) == fixture);
        var document = ParsedDocumentSerializer.Deserialize(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        var options = new ChunkerOptions(_document) { Settings = JsonDocument.Parse(Settings).RootElement };

        var chunks = await Samples.ChunkAsync(Chunkers[template], document, options);
        var actual = JsonSerializer.Serialize(chunks, _json).ReplaceLineEndings("\n") + "\n";

        var golden = SolutionRoot.Combine($"{Root}/Templates/{template}/{fixture.Replace(".parsed.json", ".chunks.json", StringComparison.Ordinal)}");
        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            await File.WriteAllTextAsync(golden, actual, TestContext.Current.CancellationToken);
        }

        File.Exists(golden).Should().BeTrue($"{template}/{fixture} has a golden chunk file; write it with PRISMRAG_UPDATE_GOLDEN=1 and review it");
        Canonical(actual).Should().Be(Canonical(await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken)), $"{template}/{fixture} chunks to its golden chunks");
    }

    private static string Canonical(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString(_json);
}

/// <summary>A template's chunker on its own three documents, for the chunker kit.</summary>
public abstract class TemplateFixture(string template, int budget = 512, bool prefixes = false, int added = 0, params string[] skipped) : ChunkerFixture
{
    public override IChunker Chunker { get; } = TemplateGoldenTests.Chunkers[template];

    public override JsonElement? Settings { get; } = JsonDocument.Parse($$"""{"chunkSize":{{budget}}}""").RootElement;

    public override int TokenBudget => budget;

    public override bool PrefixesHeadingPath => prefixes;

    public override int WordsAddedPerChunk => added;

    public override IReadOnlyList<ParsedDocument> Documents { get; } = [.. TemplateGoldenTests.Documents(template).Where(path => !skipped.Any(name => path.EndsWith(name + ".parsed.json", StringComparison.Ordinal))).Select(path => ParsedDocumentSerializer.Deserialize(File.ReadAllText(path)))];
}

// A question without an answer is left out by design.
public sealed class QaFixture() : TemplateFixture("qa", added: 2, skipped: "sheet-rows");

public sealed class TableFixture() : TemplateFixture("table", added: 7);

// A figure's description is words the kit does not count as the block's.
public sealed class ManualFixture() : TemplateFixture("manual", budget: 64, added: 2);

public sealed class PaperFixture() : TemplateFixture("paper", budget: 64, prefixes: true);

// The contents pages are removed by design.
public sealed class BookFixture() : TemplateFixture("book", budget: 64, skipped: ["headed-chapters", "chapters-in-text"]);

// An article of one line is its path, which repeats its chapter.
public sealed class LawsFixture() : TemplateFixture("laws", budget: 64, prefixes: true, added: 2);

public sealed class PresentationFixture() : TemplateFixture("presentation", budget: 512);

// A figure's description and recognised text are words the kit does not count as the block's.
public sealed class PictureFixture() : TemplateFixture("picture", added: 12);

public sealed class AudioFixture() : TemplateFixture("audio", budget: 64, added: 3);

public sealed class EmailFixture() : TemplateFixture("email", budget: 64);

[Trait("Category", "Conformance")]
public sealed class QaChunkerConformance(QaFixture fixture) : ChunkerConformanceTests<QaFixture>(fixture), IClassFixture<QaFixture>;

[Trait("Category", "Conformance")]
public sealed class TableRowChunkerConformance(TableFixture fixture) : ChunkerConformanceTests<TableFixture>(fixture), IClassFixture<TableFixture>;

[Trait("Category", "Conformance")]
public sealed class ManualChunkerConformance(ManualFixture fixture) : ChunkerConformanceTests<ManualFixture>(fixture), IClassFixture<ManualFixture>;

[Trait("Category", "Conformance")]
public sealed class PaperChunkerConformance(PaperFixture fixture) : ChunkerConformanceTests<PaperFixture>(fixture), IClassFixture<PaperFixture>;

[Trait("Category", "Conformance")]
public sealed class BookChunkerConformance(BookFixture fixture) : ChunkerConformanceTests<BookFixture>(fixture), IClassFixture<BookFixture>;

[Trait("Category", "Conformance")]
public sealed class LawsChunkerConformance(LawsFixture fixture) : ChunkerConformanceTests<LawsFixture>(fixture), IClassFixture<LawsFixture>;

[Trait("Category", "Conformance")]
public sealed class PresentationChunkerConformance(PresentationFixture fixture) : ChunkerConformanceTests<PresentationFixture>(fixture), IClassFixture<PresentationFixture>;

[Trait("Category", "Conformance")]
public sealed class PictureChunkerConformance(PictureFixture fixture) : ChunkerConformanceTests<PictureFixture>(fixture), IClassFixture<PictureFixture>;

[Trait("Category", "Conformance")]
public sealed class AudioChunkerConformance(AudioFixture fixture) : ChunkerConformanceTests<AudioFixture>(fixture), IClassFixture<AudioFixture>;

[Trait("Category", "Conformance")]
public sealed class EmailChunkerConformance(EmailFixture fixture) : ChunkerConformanceTests<EmailFixture>(fixture), IClassFixture<EmailFixture>;
