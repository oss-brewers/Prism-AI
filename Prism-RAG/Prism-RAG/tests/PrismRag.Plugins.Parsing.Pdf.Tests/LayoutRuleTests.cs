using PrismRag.Abstractions.Documents;
using PrismRag.Plugins.Parsing.Pdf.Layout;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

internal static class Make
{
    public static PageRegion Region(LayoutRegionKind kind, double x0, double y0, double x1, double y1, params TextLine[] lines) =>
        new() { Kind = kind, Box = new Box(x0, y0, x1, y1), Lines = [.. lines] };

    public static TextLine Line(string text, double x0, double y0, double x1, double y1, double size = 10, bool bold = false) => new(new Box(x0, y0, x1, y1), text, size, bold);

    public static LayoutItem Item(ItemKind kind, int page, string text, double x0 = 50, double y0 = 100, double x1 = 500, double y1 = 120, double size = 10) =>
        new() { Kind = kind, PageIndex = page, Box = new Box(x0, y0, x1, y1), Text = text, FontSize = size };

    public static PageItems Page(int index, params LayoutItem[] items) => new(index, 595, 842, false, items);
}

[Trait("Category", "Unit")]
public sealed class PageClassifierTests
{
    private static readonly PageRegion[] _regions = [Make.Region(LayoutRegionKind.Text, 50, 50, 550, 150), Make.Region(LayoutRegionKind.Text, 50, 200, 550, 300), Make.Region(LayoutRegionKind.Figure, 50, 400, 550, 700)];

    [Fact]
    public void A_page_whose_words_fill_its_text_regions__is_digital()
    {
        PageClassifier.IsScanned(_regions, [Make.Line("a", 60, 60, 80, 70), Make.Line("b", 60, 210, 80, 220)], 0.7).Should().BeFalse();
    }

    [Fact]
    public void A_page_without_words__is_scanned()
    {
        PageClassifier.IsScanned(_regions, [], 0.7).Should().BeTrue();
    }

    [Fact]
    public void A_page_whose_words_cover_part_of_its_text__is_read_from_its_image()
    {
        var regions = _regions.Append(Make.Region(LayoutRegionKind.Text, 50, 320, 550, 380)).ToArray();

        PageClassifier.IsScanned(regions, [Make.Line("a", 60, 60, 80, 70)], 0.7).Should().BeTrue("one of three text regions holds a word");
    }

    [Fact]
    public void The_boundary_is_seventy_per_cent_of_the_text_area__and_a_page_without_text_regions_is_digital()
    {
        PageRegion[] regions = [Make.Region(LayoutRegionKind.Text, 0, 0, 100, 70), Make.Region(LayoutRegionKind.Text, 0, 100, 100, 130)];

        PageClassifier.IsScanned(regions, [Make.Line("a", 10, 10, 20, 20)], 0.7).Should().BeFalse("seventy of a hundred is enough");
        PageClassifier.IsScanned(regions, [Make.Line("a", 10, 10, 20, 20)], 0.71).Should().BeTrue();
        PageClassifier.IsScanned([Make.Region(LayoutRegionKind.Figure, 0, 0, 10, 10)], [Make.Line("a", 1, 1, 2, 2)], 0.7).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class RegionAssignerTests
{
    [Fact]
    public void A_line_inside_a_region__is_assigned_to_it__and_one_astride_two_goes_to_the_larger_overlap()
    {
        var upper = Make.Region(LayoutRegionKind.Text, 0, 0, 200, 100);
        var lower = Make.Region(LayoutRegionKind.Text, 0, 100, 200, 200);

        var loose = RegionAssigner.AssignLines([upper, lower], [Make.Line("inside", 10, 10, 100, 20), Make.Line("astride", 10, 90, 100, 130), Make.Line("outside", 300, 300, 400, 310)], 0.5);

        upper.Lines.Select(line => line.Text).Should().Equal("inside");
        lower.Lines.Select(line => line.Text).Should().Equal("astride");
        loose.Select(line => line.Text).Should().Equal("outside");
    }

    [Fact]
    public void Orphan_lines__are_grouped_into_paragraphs_by_nearness()
    {
        var groups = RegionAssigner.ParagraphsOf([Make.Line("one", 0, 0, 100, 10), Make.Line("two", 0, 12, 100, 22), Make.Line("far", 0, 100, 100, 110), Make.Line("aside", 300, 12, 400, 22)]);

        groups.Select(group => string.Join('|', group.Lines.Select(line => line.Text))).Should().BeEquivalentTo(["one|two", "far", "aside"]);
        groups.Should().OnlyContain(group => group.Kind == LayoutRegionKind.Text);
    }

    [Fact]
    public void Words__go_to_the_region_holding_their_centre__or_to_one_they_are_level_with_and_near__and_make_lines()
    {
        var text = Make.Region(LayoutRegionKind.Text, 0, 0, 100, 30);
        var table = Make.Region(LayoutRegionKind.Table, 0, 200, 300, 300);

        var loose = RegionAssigner.AssignWords([text, table], [Make.Line("Hello", 10, 2, 40, 12), Make.Line("world", 45, 2, 80, 12), Make.Line("edge", 104, 2, 130, 12), Make.Line("cell", 10, 210, 30, 220), Make.Line("alone", 10, 500, 40, 510), Make.Line("gap", 400, 500, 440, 510)], 1.5);

        text.Lines.Select(line => line.Text).Should().Equal("Hello world edge");
        table.Lines.Select(line => line.Text).Should().Equal("cell");
        loose.Select(line => line.Text).Should().Equal("alone", "gap");
    }

    [Fact]
    public void Text_inside_a_figure__stays_with_it__unless_the_figure_is_mostly_text()
    {
        var chart = Make.Region(LayoutRegionKind.Figure, 0, 0, 200, 200, Make.Line("axis", 0, 190, 40, 200));
        var mistaken = Make.Region(LayoutRegionKind.Figure, 0, 300, 100, 340, Make.Line("all text", 0, 300, 100, 340));
        List<PageRegion> regions = [chart, mistaken];

        var loose = RegionAssigner.SettleFigures(regions, 0.25);

        regions.Should().ContainSingle().Which.Should().BeSameAs(chart);
        chart.Inner.Select(line => line.Text).Should().Equal("axis");
        chart.Lines.Should().BeEmpty();
        loose.Select(line => line.Text).Should().Equal("all text");
    }

    [Fact]
    public void Words_of_scripts_without_spaces__join_without_them__and_lines_split_at_column_gaps()
    {
        var joined = RegionAssigner.Join([Make.Line("中文", 0, 0, 20, 10), Make.Line("文本", 21, 0, 40, 10), Make.Line("end", 41, 0, 60, 10, bold: true)]);
        var split = RegionAssigner.GroupIntoLines([Make.Line("left", 0, 0, 20, 10), Make.Line("right", 200, 0, 220, 10)], splitAtGaps: true);

        joined.Text.Should().Be("中文文本 end");
        joined.Bold.Should().BeFalse();
        split.Should().HaveCount(2);
        Radicals.ToIdeographs("⼈⻬ x").Should().Be("人齐 x");
        Radicals.ToIdeographs("plain").Should().Be("plain");
    }
}

[Trait("Category", "Unit")]
public sealed class ReadingOrderResolverTests
{
    private static string Order(bool multiColumn, params PageRegion[] regions) =>
        string.Join(' ', ReadingOrderResolver.Order(regions, multiColumn).Select(region => region.Lines[0].Text));

    private static PageRegion R(string name, double x0, double y0, double x1, double y1) => Make.Region(LayoutRegionKind.Text, x0, y0, x1, y1, Make.Line(name, x0, y0, x1, y1));

    [Fact]
    public void One_column__reads_top_to_bottom()
    {
        Order(true, R("c", 50, 300, 550, 350), R("a", 50, 100, 550, 150), R("b", 50, 200, 550, 250)).Should().Be("a b c");
    }

    [Fact]
    public void Two_columns__read_the_left_column_first()
    {
        Order(true, R("l1", 50, 100, 280, 200), R("r1", 310, 100, 540, 200), R("l2", 50, 220, 280, 400), R("r2", 310, 220, 540, 400)).Should().Be("l1 l2 r1 r2");
    }

    [Fact]
    public void Three_columns__read_left_to_right()
    {
        Order(true, R("c", 400, 100, 540, 300), R("a", 50, 100, 190, 300), R("b", 220, 100, 370, 300), R("a2", 50, 320, 190, 500)).Should().Be("a a2 b c");
    }

    [Fact]
    public void A_full_width_heading__splits_the_columns_above_from_those_below()
    {
        Order(true, R("l1", 50, 100, 280, 200), R("r1", 310, 100, 540, 200), R("head", 50, 220, 540, 240), R("l2", 50, 260, 280, 400), R("r2", 310, 260, 540, 400))
            .Should().Be("l1 r1 head l2 r2");
    }

    [Fact]
    public void A_sidebar__is_read_after_the_main_column_it_stands_beside()
    {
        Order(true, R("main1", 50, 100, 380, 300), R("main2", 50, 320, 380, 600), R("side", 410, 120, 540, 260)).Should().Be("main1 main2 side");
    }

    [Fact]
    public void A_centred_title_above_a_short_left_heading__comes_first()
    {
        Order(true, R("heading", 50, 140, 150, 160), R("title", 200, 100, 400, 120), R("text", 50, 170, 540, 300)).Should().Be("title heading text");
    }

    [Fact]
    public void With_multi_column_off__the_order_is_top_to_bottom_left_to_right()
    {
        Order(false, R("l2", 50, 220, 280, 400), R("r1", 310, 100, 540, 200), R("l1", 50, 100, 280, 200)).Should().Be("l1 r1 l2");
        Order(true, R("only", 0, 0, 1, 1)).Should().Be("only");
    }
}

[Trait("Category", "Unit")]
public sealed class ParagraphMergerTests
{
    private static readonly PdfLayoutOptions _options = new();

    private static IReadOnlyList<string> Paragraphs(params TextLine[] lines) => [.. ParagraphMerger.Paragraphs(lines, _options).Select(line => line.Text)];

    [Fact]
    public void Lines_within_the_gap__are_merged()
    {
        Paragraphs(Make.Line("The first line", 50, 100, 400, 110), Make.Line("and the second.", 50, 113, 300, 123)).Should().Equal("The first line and the second.");
    }

    [Fact]
    public void A_larger_gap__splits()
    {
        Paragraphs(Make.Line("One.", 50, 100, 400, 110), Make.Line("Two.", 50, 140, 300, 150)).Should().Equal("One.", "Two.");
    }

    [Fact]
    public void An_indented_line__starts_a_paragraph()
    {
        Paragraphs(Make.Line("End of one.", 50, 100, 400, 110), Make.Line("Start of two", 70, 113, 400, 123), Make.Line("goes on.", 50, 126, 200, 136)).Should().Equal("End of one.", "Start of two goes on.");
    }

    [Fact]
    public void A_change_of_font_size__splits__and_a_hyphen_at_the_end_of_a_line_joins_the_word()
    {
        Paragraphs(Make.Line("Small", 50, 100, 400, 110, size: 10), Make.Line("Large", 50, 112, 400, 126, size: 14)).Should().Equal("Small", "Large");
        Paragraphs(Make.Line("an exam-", 50, 100, 400, 110), Make.Line("ple of it", 50, 113, 400, 123)).Should().Equal("an example of it");
        Paragraphs(Make.Line("中文", 50, 100, 400, 110), Make.Line("文本", 50, 113, 400, 123)).Should().Equal("中文文本");
        ParagraphMerger.Paragraphs([], _options).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class TableAssemblerTests
{
    private static TableCell Cell(int row, int column, double x0, double y0, double x1, double y1, int rowSpan = 1, int columnSpan = 1, bool header = false, string text = "") =>
        new(row, column, text, rowSpan, columnSpan, header) { Box = new BoundingBox(x0, y0, x1, y1) };

    [Fact]
    public void Cells__are_filled_from_the_words_they_hold__and_empty_ones_are_kept()
    {
        var table = new PageRegion
        {
            Kind = LayoutRegionKind.Table,
            Box = new Box(0, 0, 200, 40),
            Cells = [Cell(0, 0, 0, 0, 100, 20, header: true), Cell(0, 1, 100, 0, 200, 20, header: true), Cell(1, 0, 0, 20, 100, 40), Cell(1, 1, 100, 20, 200, 40)],
            Lines = [Make.Line("Name", 5, 5, 40, 15), Make.Line("Total", 105, 5, 140, 15), Make.Line("tea", 5, 25, 30, 35), Make.Line("astray", 250, 25, 280, 35)],
        };

        var (cells, html) = TableAssembler.Assemble(table)!.Value;

        cells.Select(cell => cell.Text).Should().Equal("Name", "Total", "tea", "astray");
        html.Should().Be("<table><thead><tr><th>Name</th><th>Total</th></tr></thead><tbody><tr><td>tea</td><td>astray</td></tr></tbody></table>");
    }

    [Fact]
    public void Spans__are_rendered_in_the_html__and_text_is_encoded()
    {
        var html = TableAssembler.Html([Cell(0, 0, 0, 0, 1, 1, rowSpan: 2, text: "a<b"), Cell(0, 1, 0, 0, 1, 1, columnSpan: 2, text: "c"), Cell(1, 1, 0, 0, 1, 1, text: ""), Cell(1, 2, 0, 0, 1, 1, text: "d")]);

        html.Should().Be("<table><tbody><tr><td rowspan=\"2\">a&lt;b</td><td colspan=\"2\">c</td></tr><tr><td></td><td>d</td></tr></tbody></table>");
    }

    [Fact]
    public void Without_a_structure__there_is_no_table__and_a_cell_read_from_the_image_keeps_its_text()
    {
        TableAssembler.Assemble(Make.Region(LayoutRegionKind.Table, 0, 0, 10, 10)).Should().BeNull();
        var read = new PageRegion { Kind = LayoutRegionKind.Table, Box = new Box(0, 0, 100, 20), Cells = [Cell(0, 0, 0, 0, 100, 20, text: "from the image")] };
        TableAssembler.Assemble(read)!.Value.Cells.Single().Text.Should().Be("from the image");
    }
}

[Trait("Category", "Unit")]
public sealed class CaptionLinkerTests
{
    [Fact]
    public void A_caption_below_a_figure__and_one_above_a_table__are_linked()
    {
        LayoutItem[] items =
        [
            Make.Item(ItemKind.Figure, 0, "", 50, 100, 500, 300),
            Make.Item(ItemKind.Caption, 0, "Figure 1: a chart", 50, 305, 500, 315),
            Make.Item(ItemKind.Caption, 0, "Table 1: prices", 50, 400, 500, 410),
            Make.Item(ItemKind.Table, 0, "", 50, 414, 500, 600),
        ];

        CaptionLinker.Link(items, 1.5).Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 0, [2] = 3 });
    }

    [Fact]
    public void A_distant_caption__is_not_linked__nor_one_on_another_page()
    {
        LayoutItem[] items = [Make.Item(ItemKind.Figure, 0, "", 50, 100, 500, 300), Make.Item(ItemKind.Caption, 0, "Far", 50, 400, 500, 410), Make.Item(ItemKind.Caption, 1, "Other page", 50, 305, 500, 315)];

        CaptionLinker.Link(items, 1.5).Should().BeEmpty();
    }

    [Fact]
    public void Of_two_figures__the_nearest_takes_the_caption()
    {
        LayoutItem[] items = [Make.Item(ItemKind.Figure, 0, "", 50, 100, 500, 290), Make.Item(ItemKind.Caption, 0, "Caption", 50, 300, 500, 310), Make.Item(ItemKind.Figure, 0, "", 50, 314, 500, 500)];

        CaptionLinker.Link(items, 1.5).Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 0 }, "a figure's caption is below it");
    }
}

[Trait("Category", "Unit")]
public sealed class CrossPageMergerTests
{
    [Fact]
    public void A_sentence_that_continues_on_the_next_page__is_merged()
    {
        var merged = CrossPageMerger.Merge([Make.Page(0, Make.Item(ItemKind.Paragraph, 0, "The storm grew worse and the")), Make.Page(1, Make.Item(ItemKind.Header, 1, "Header"), Make.Item(ItemKind.Paragraph, 1, "keeper lit the lamp."))]);

        merged.Should().HaveCount(2);
        merged[0].Text.Should().Be("The storm grew worse and the keeper lit the lamp.");
        merged[0].Continuations.Should().ContainSingle().Which.PageIndex.Should().Be(1);
        CrossPageMerger.Continues("a hyphen-", "Ated").Should().BeTrue();
    }

    [Fact]
    public void A_new_paragraph__is_not_merged()
    {
        CrossPageMerger.Merge([Make.Page(0, Make.Item(ItemKind.Paragraph, 0, "It ended.")), Make.Page(1, Make.Item(ItemKind.Paragraph, 1, "a new one"))]).Should().HaveCount(2);
        CrossPageMerger.Merge([Make.Page(0, Make.Item(ItemKind.Paragraph, 0, "It goes on")), Make.Page(1, Make.Item(ItemKind.Paragraph, 1, "Capital start"))]).Should().HaveCount(2);
        CrossPageMerger.Continues("", "x").Should().BeFalse();
    }

    [Fact]
    public void A_table_that_continues_with_the_same_columns_and_no_header__is_merged()
    {
        TableCell[] head = [new(0, 0, "Name", IsHeader: true), new(0, 1, "Total", IsHeader: true), new(1, 0, "tea"), new(1, 1, "3")];
        TableCell[] rest = [new(0, 0, "milk"), new(0, 1, "2")];

        var merged = CrossPageMerger.Merge([Make.Page(0, Make.Item(ItemKind.Table, 0, "") with { Cells = head }), Make.Page(1, Make.Item(ItemKind.Table, 1, "") with { Cells = rest })]);

        merged.Should().ContainSingle().Which.Cells.Select(cell => (cell.Row, cell.Text)).Should().Contain((2, "milk"));
    }

    [Fact]
    public void A_table_with_another_column_count__is_not_merged()
    {
        TableCell[] two = [new(0, 0, "a"), new(0, 1, "b")];
        TableCell[] three = [new(0, 0, "a"), new(0, 1, "b"), new(0, 2, "c")];

        CrossPageMerger.Merge([Make.Page(0, Make.Item(ItemKind.Table, 0, "") with { Cells = two }), Make.Page(1, Make.Item(ItemKind.Table, 1, "") with { Cells = three })]).Should().HaveCount(2);
    }
}

[Trait("Category", "Unit")]
public sealed class HeaderFooterRemoverTests
{
    private static PageItems[] Pages(int count, Func<int, LayoutItem[]> items) => [.. Enumerable.Range(0, count).Select(index => Make.Page(index, items(index)))];

    [Fact]
    public void A_recurring_header_with_a_changing_page_number__is_removed__as_are_classed_headers()
    {
        var pages = Pages(4, index => [Make.Item(ItemKind.Paragraph, index, $"Annual report — page {index + 1}", 50, 20, 300, 30), Make.Item(ItemKind.Paragraph, index, $"Body {index}"), Make.Item(ItemKind.Footer, index, "x", 50, 800, 100, 810)]);

        var kept = HeaderFooterRemover.Remove(pages, 0.5, remove: true);

        kept.SelectMany(page => page.Items).Select(item => item.Text).Should().Equal("Body 0", "Body 1", "Body 2", "Body 3");
    }

    [Fact]
    public void Text_on_fewer_than_half_the_pages__is_kept__and_with_the_option_off_everything_is()
    {
        var pages = Pages(4, index => index == 0 ? [Make.Item(ItemKind.Paragraph, 0, "Draft", 50, 20, 100, 30)] : [Make.Item(ItemKind.Paragraph, index, "Body")]);

        HeaderFooterRemover.Remove(pages, 0.5, remove: true).SelectMany(page => page.Items).Should().HaveCount(4);
        HeaderFooterRemover.Remove(pages, 0.5, remove: false).Should().BeSameAs(pages);
    }
}

[Trait("Category", "Unit")]
public sealed class ContentsPageRemoverTests
{
    [Fact]
    public void A_contents_page__is_detected_and_removed()
    {
        var contents = Make.Page(0) with { Lines = ["Contents", "1 Introduction ........ 3", "2 Methods .......... 7", "3 Results   12", "4 Discussion … 20"] };
        var body = Make.Page(1, Make.Item(ItemKind.Paragraph, 1, "Introduction text."));

        ContentsPageRemover.Remove([contents, body], 0.6, remove: true).Should().ContainSingle().Which.PageIndex.Should().Be(1);
        ContentsPageRemover.Remove([contents, body], 0.6, remove: false).Should().HaveCount(2);
    }

    [Fact]
    public void An_ordinary_numbered_list__is_not_removed()
    {
        var page = Make.Page(0) with { Lines = ["Steps to follow:", "1. Open the valve.", "2. Wait for the pressure to fall.", "3. Close it again."] };

        ContentsPageRemover.IsContents(page, 0.6).Should().BeFalse();
        ContentsPageRemover.IsContents(Make.Page(0, Make.Item(ItemKind.Paragraph, 0, "Only one line")), 0.6).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class HeadingLevelAssignerTests
{
    [Fact]
    public void The_outline_s_levels__are_applied()
    {
        var items = HeadingLevelAssigner.Assign([Make.Item(ItemKind.Heading, 0, "Methods  used"), Make.Item(ItemKind.Paragraph, 0, "text")], [(1, "Introduction"), (2, "methods used")]);

        items[0].Level.Should().Be(2);
        items[1].Level.Should().Be(0);
    }

    [Fact]
    public void Without_an_outline__font_sizes_are_ranked()
    {
        var items = HeadingLevelAssigner.Assign([Make.Item(ItemKind.Heading, 0, "Big", size: 18), Make.Item(ItemKind.Heading, 0, "Small", size: 12), Make.Item(ItemKind.Heading, 0, "Big again", size: 18), Make.Item(ItemKind.Heading, 0, "Unknown", size: 0)], []);

        items.Select(item => item.Level).Should().Equal(1, 2, 1, 1);
    }

    [Fact]
    public void A_numbering_pattern__gives_its_depth()
    {
        var items = HeadingLevelAssigner.Assign([Make.Item(ItemKind.Heading, 0, "1.2.3 Detail", size: 18), Make.Item(ItemKind.Heading, 0, "2. Overview", size: 10), Make.Item(ItemKind.Heading, 0, "1.2.3.4.5.6.7 Deep")], []);

        items.Select(item => item.Level).Should().Equal(3, 1, 6);
    }
}
