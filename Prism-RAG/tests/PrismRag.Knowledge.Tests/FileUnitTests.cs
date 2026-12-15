using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Endpoints;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Unit")]
public sealed class PreviewRendererTests
{
    [Theory]
    [InlineData("application/pdf", "original")]
    [InlineData("text/plain; charset=utf-8", "original")]
    [InlineData("text/markdown", "original")]
    [InlineData("image/png", "original")]
    [InlineData("audio/mpeg", "original")]
    [InlineData("video/mp4", "original")]
    [InlineData("text/html", "converted")]
    [InlineData("image/svg+xml", "converted")]
    [InlineData("message/rfc822", "converted")]
    [InlineData("application/epub+zip", "converted")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "converted")]
    [InlineData("application/vnd.oasis.opendocument.text", "converted")]
    [InlineData("application/vnd.ms-excel", "converted")]
    [InlineData("application/msword", "converted")]
    [InlineData("text/csv", "original")]
    [InlineData("application/json", "original")]
    [InlineData("application/xhtml+xml", "converted")]
    [InlineData("application/xml", "converted")]
    [InlineData("text/xml", "converted")]
    [InlineData("application/vnd.ms-outlook", "converted")]
    [InlineData("application/rtf", "converted")]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "converted")]
    [InlineData("application/zip", null)]
    [InlineData("application/octet-stream", null)]
    public void Each_type__is_previewed_as_it_is__converted__or_not_at_all(string mediaType, string? kind)
    {
        PreviewRenderer.KindOf(mediaType).Should().Be(kind);
    }

    [Fact]
    public void A_page_of_blocks__escapes_every_text__and_draws_each_kind_of_block()
    {
        var document = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "html", ParserId = "web.html", Title = "<Title>" },
            Blocks =
            [
                new HeadingBlock(9, "Head & <b>") { Order = 0 },
                new ParagraphBlock("<script>alert(1)</script>") { Order = 1 },
                new ListItemBlock(1, false, "Item") { Order = 2 },
                new TableBlock("<table/>", [new TableCell(0, 0, "Name", IsHeader: true), new TableCell(1, 0, "Bob")], "People") { Order = 3 },
                new TableBlock("<table/>", [new TableCell(0, 0, "Only")]) { Order = 4 },
                new FigureBlock("img", "A chart", "Rising", "Q1") { Order = 5 },
                new CodeBlock("cs", "var x = 1 < 2;") { Order = 6 },
                new FormulaBlock("E=mc^2") { Order = 7 },
                new FormulaBlock("x", "x alone") { Order = 8 },
                new HeaderFooterBlock(true, "Page header") { Order = 9 },
                new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Ada", "Hello") { Order = 10 },
                new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(1), null, "Nobody") { Order = 11 },
                new RecordBlock(new Dictionary<string, string?> { ["Name"] = "Bob" }, 0) { Order = 12 },
            ],
        };

        var page = PreviewRenderer.Render(document, "page.html");

        page.Should().Contain("<title>&lt;Title&gt;</title>").And.Contain("<h6>Head &amp; &lt;b&gt;</h6>");
        page.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;").And.NotContain("<script");
        page.Should().Contain("<ul><li>Item</li></ul>").And.Contain("<caption>People</caption>").And.Contain("<th>Name</th>").And.Contain("<td>Bob</td>");
        page.Should().Contain("A chart — Rising — Q1").And.Contain("var x = 1 &lt; 2;").And.Contain("E=mc^2").And.Contain("x alone");
        page.Should().NotContain("Page header");
        page.Should().Contain("Ada: Hello").And.Contain("<p>Nobody</p>").And.Contain("Name: Bob");
        PreviewRenderer.Render(document with { Info = document.Info with { Title = null } }, "fallback.html").Should().Contain("<title>fallback.html</title>");
    }
}

[Trait("Category", "Unit")]
public sealed class UrlImportNameTests
{
    private static HttpResponseMessage Response(string? type = null, string? fileName = null)
    {
        var response = new HttpResponseMessage { Content = new ByteArrayContent([]) };
        if (type is not null)
        {
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        }

        if (fileName is not null)
        {
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = fileName };
        }

        return response;
    }

    [Fact]
    public void A_name__comes_from_the_response__the_last_segment__or_the_host__with_the_extension_of_its_type()
    {
        using var given = Response("application/pdf", "\"Report 2024.pdf\"");
        using var windows = Response("text/plain", "\"C:\\reports\\2024.txt\"");
        using var segment = Response("text/html");
        using var root = Response("application/json");
        using var unknown = Response("application/x-thing");
        using var none = Response();
        using var csv = Response("text/csv");
        using var long_ = Response("text/plain");

        UrlImporter.NameOf(given, new Uri("https://example.org/download?id=7")).Should().Be("Report 2024.pdf");
        UrlImporter.NameOf(windows, new Uri("https://example.org/download?id=8")).Should().Be("2024.txt", "the folders of a Windows path are dropped on every system");
        UrlImporter.NameOf(segment, new Uri("https://example.org/guides/leave%20policy")).Should().Be("leave policy.html");
        UrlImporter.NameOf(root, new Uri("https://example.org/")).Should().Be("example.org");
        UrlImporter.NameOf(unknown, new Uri("https://example.org/thing")).Should().Be("thing");
        UrlImporter.NameOf(none, new Uri("https://example.org/data.bin")).Should().Be("data.bin");
        UrlImporter.NameOf(csv, new Uri("https://example.org/prices")).Should().Be("prices.csv");
        UrlImporter.NameOf(long_, new Uri($"https://example.org/{new string('a', 300)}")).Should().HaveLength(ItemNames.MaximumLength);
        foreach (var (type, extension) in new[] { ("text/markdown", ".md"), ("application/xml", ".xml"), ("image/png", ".png"), ("image/jpeg", ".jpg"), ("text/plain", ".txt") })
        {
            using var typed = Response(type);
            UrlImporter.NameOf(typed, new Uri("https://example.org/file")).Should().Be($"file{extension}");
        }
    }
}

[Trait("Category", "Unit")]
public sealed class FileItemTests
{
    [Fact]
    public void A_name__is_trimmed__has_no_slash__and_is_keyed_by_its_upper_case()
    {
        ItemNames.Check(" Report ").Value.Should().Be("Report");
        ItemNames.Check("a/b").IsFailure.Should().BeTrue();
        ItemNames.Check("a\\b").IsFailure.Should().BeTrue();
        ItemNames.Check("..").IsFailure.Should().BeTrue();
        ItemNames.Check(new string('x', 256)).IsFailure.Should().BeTrue();
        ItemNames.Check(null).IsFailure.Should().BeTrue();
        ItemNames.KeyOf(" report.PDF ").Should().Be("REPORT.PDF");
    }

    [Fact]
    public void A_folder__contains_those_below_it__and_takes_a_new_path_when_it_moves()
    {
        var now = DateTimeOffset.UnixEpoch;
        var root = Folder.Create(Guid.CreateVersion7(), WorkspaceId.New(), null, "Root", UserId.New(), now).Value;
        var child = Folder.Create(Guid.CreateVersion7(), root.WorkspaceId, root, "Child", UserId.New(), now).Value;
        var grandchild = Folder.Create(Guid.CreateVersion7(), root.WorkspaceId, child, "Grandchild", UserId.New(), now).Value;
        var other = Folder.Create(Guid.CreateVersion7(), root.WorkspaceId, null, "Other", UserId.New(), now).Value;

        root.Contains(grandchild).Should().BeTrue();
        root.Contains(root).Should().BeTrue();
        child.Contains(root).Should().BeFalse();
        var old = child.Path;
        child.MoveTo(other, now);
        grandchild.Rebase(old, child.Path);
        other.Contains(grandchild).Should().BeTrue();
        grandchild.Path.Should().StartWith(other.Path);
        child.Rename("a/b", now).IsFailure.Should().BeTrue();
        Folder.Create(Guid.CreateVersion7(), root.WorkspaceId, null, "", UserId.New(), now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_relative_path_of_a_folder_upload__keeps_its_safe_segments()
    {
        FileEndpointModule.SegmentsOf("reports/2024/q1.pdf").Should().Equal("reports", "2024", "q1.pdf");
        FileEndpointModule.SegmentsOf("../../etc/passwd").Should().Equal("etc", "passwd");
        FileEndpointModule.SegmentsOf("a\\.\\b//c.txt").Should().Equal("a", "b", "c.txt");
        FileEndpointModule.SegmentsOf("..").Should().BeEmpty();
    }

    [Fact]
    public void The_positions_of_a_record__are_read_whatever_the_case_of_their_names()
    {
        var pascal = JsonDocument.Parse("""[{"PageIndex":2,"Box":{"Left":1,"Top":2,"Right":3,"Bottom":4}}]""").RootElement;
        var camel = JsonDocument.Parse("""[{"pageIndex":0,"box":{"left":5,"top":6,"right":7}}, {"pageIndex":"x"}, 7]""").RootElement;

        IndexValues.Positions(pascal).Should().BeEquivalentTo([new Contracts.ChunkPosition(2, [1, 2, 3, 4])]);
        IndexValues.Positions(camel)!.Single().Box.Should().Equal(5, 6, 7, 0);
        IndexValues.Positions(new[] { new Position(1, new BoundingBox(1, 1, 2, 2)) })!.Single().Page.Should().Be(1);
        IndexValues.Positions(null).Should().BeNull();
        IndexValues.Positions(JsonDocument.Parse("{}").RootElement).Should().BeNull();
        IndexValues.Positions(JsonDocument.Parse("[]").RootElement).Should().BeNull();
    }

    [Fact]
    public void The_values_of_a_record__read_as_texts_numbers_lists_and_flags__from_JSON_or_from_CLR_values()
    {
        static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

        IndexValues.Text(null).Should().BeNull();
        IndexValues.Text("a").Should().Be("a");
        IndexValues.Text(J("\"b\"")).Should().Be("b");
        IndexValues.Text(J("null")).Should().BeNull();
        IndexValues.Text(J("12")).Should().Be("12");
        IndexValues.Text(3.5).Should().Be("3.5");
        IndexValues.Number(J("4")).Should().Be(4);
        IndexValues.Number(J("\"5.5\"")).Should().Be(5.5);
        IndexValues.Number(J("\"many\"")).Should().Be(0);
        IndexValues.Number(7).Should().Be(7);
        IndexValues.Number("8").Should().Be(8);
        IndexValues.Number("eight").Should().Be(0);
        IndexValues.Number(null).Should().Be(0);
        IndexValues.List(J("[1,2]")).Should().HaveCount(2);
        IndexValues.List("text").Should().BeEmpty();
        IndexValues.List(new[] { 1, 2, 3 }).Should().HaveCount(3);
        IndexValues.List(5).Should().BeEmpty();
        IndexValues.Texts("one").Should().Equal("one");
        IndexValues.Texts(J("\"two\"")).Should().Equal("two");
        IndexValues.Texts(J("[\"a\",null,\"b\"]")).Should().Equal("a", "b");
        IndexValues.Flag(true).Should().BeTrue();
        IndexValues.Flag(J("true")).Should().BeTrue();
        IndexValues.Flag(J("false")).Should().BeFalse();
        IndexValues.Flag("yes").Should().BeNull();
    }
}
