using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using PrismRag.Abstractions.Agents;
using PrismRag.Conformance;
using UglyToad.PdfPig;

namespace PrismRag.Plugins.Nodes.Tests;

internal static class Data
{
    public static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
}

/// <summary>Data operations (WP-8.10, FR-AGT-024): each operation on an object and on a list of objects.</summary>
[Trait("Category", "Unit")]
public sealed class DataOperationsNodeTests
{
    private static readonly JsonElement _people = Data.Parse("""[{"name":"Dana","team":"sales","age":41},{"name":"Lee","team":"ops","age":29},{"name":"Sam","team":"sales"}]""");

    [Fact]
    public void Select_remove_rename_and_append__change_each_object_s_keys()
    {
        DataOperationsNodeFactory.Apply("select", _people, Data.Json(new { keys = new[] { "name" } })).GetRawText().Should().Be("""[{"name":"Dana"},{"name":"Lee"},{"name":"Sam"}]""");
        DataOperationsNodeFactory.Apply("remove", _people[0], Data.Json(new { keys = new[] { "age", "missing" } })).GetRawText().Should().Be("""{"name":"Dana","team":"sales"}""");
        DataOperationsNodeFactory.Apply("rename", _people[1], Data.Json(new { mapping = new { name = "fullName", team = "" } })).GetRawText().Should().Be("""{"fullName":"Lee","team":"ops","age":29}""");
        DataOperationsNodeFactory.Apply("append", _people[2], Data.Json(new { values = new { age = 35, active = true } })).GetRawText().Should().Be("""{"name":"Sam","team":"sales","age":35,"active":true}""");
        DataOperationsNodeFactory.Apply("select", Data.Json("text"), Data.Json(new { keys = new[] { "a" } })).GetString().Should().Be("text", "a value that is not an object is kept");
        DataOperationsNodeFactory.Apply("spin", _people[0], Data.Json(new { })).Should().BeEquivalentTo(_people[0]);
    }

    [Fact]
    public void Filter__keeps_the_objects_that_meet_the_conditions__and_an_object_that_does_not_becomes_null()
    {
        var sales = Data.Json(new { conditions = new[] { new { key = "team", @operator = "=", value = "SALES" } } });
        var older = Data.Json(new { conditions = new object[] { new { key = "age", @operator = ">", value = 30 }, new { key = "age", @operator = "is empty" } }, logic = "or" });

        DataOperationsNodeFactory.Apply("filter", _people, sales).GetArrayLength().Should().Be(2);
        DataOperationsNodeFactory.Apply("filter", _people, older).EnumerateArray().Select(person => person.GetProperty("name").GetString()).Should().Equal("Dana", "Sam");
        DataOperationsNodeFactory.Apply("filter", _people[1], sales).ValueKind.Should().Be(JsonValueKind.Null);
        DataOperationsNodeFactory.Apply("filter", _people[0], Data.Json(new { })).Should().BeEquivalentTo(_people[0], "no condition keeps everything");
    }

    [Theory]
    [InlineData("=", "Dana", true)]
    [InlineData("≠", "Dana", false)]
    [InlineData("contains", "an", true)]
    [InlineData("not contains", "an", false)]
    [InlineData("starts with", "da", true)]
    [InlineData("ends with", "NA", true)]
    [InlineData("in", null, true)]
    [InlineData("not in", null, false)]
    [InlineData("is not empty", null, true)]
    [InlineData("sideways", "x", false)]
    public void Each_operator__tests_a_field(string op, string? value, bool expected)
    {
        object? compared = op is "in" or "not in" ? new[] { "Lee", "Dana" } : value;

        DataConditions.Matches(_people[0], Data.Json(new { key = "name", @operator = op, value = compared })).Should().Be(expected);
    }

    [Fact]
    public void Numbers_compare_as_numbers__a_list_contains_its_items__and_a_dotted_key_reads_a_nested_field()
    {
        var item = Data.Parse("""{"score":"10","tags":["a","b"],"owner":{"name":"Dana"}}""");

        DataConditions.Matches(item, Data.Json(new { key = "score", @operator = "≥", value = 9 })).Should().BeTrue("'10' is read as a number against 9");
        DataConditions.Matches(item, Data.Json(new { key = "score", @operator = "<", value = 9 })).Should().BeFalse();
        DataConditions.Matches(item, Data.Json(new { key = "tags", @operator = "contains", value = "b" })).Should().BeTrue();
        DataConditions.Matches(item, Data.Json(new { key = "owner.name", @operator = "=", value = "dana" })).Should().BeTrue();
        DataConditions.Matches(item, Data.Json(new { key = "owner.missing", @operator = "is empty" })).Should().BeTrue();
        DataConditions.Matches(Data.Json(5), Data.Json(new { @operator = "≤", value = "5" })).Should().BeTrue("a condition without a key tests the value itself");
        DataConditions.TextOf(Data.Parse("true")).Should().Be("true");
        DataConditions.TextOf(Data.Parse("false")).Should().Be("false");
    }

    [Theory]
    [InlineData("""{"n":7}""", "=", "8", false)]
    [InlineData("""{"n":7}""", "≠", "8", true)]
    [InlineData("""{"n":7}""", ">", "6", true)]
    [InlineData("""{"n":7}""", ">", "7", false)]
    [InlineData("""{"n":7}""", "≥", "8", false)]
    [InlineData("""{"n":7}""", "<", "8", true)]
    [InlineData("""{"n":7}""", "≤", "6", false)]
    [InlineData("""{"n":"seven"}""", "contains", "\"eight\"", false)]
    [InlineData("""{"n":"seven"}""", "not contains", "\"eight\"", true)]
    [InlineData("""{"n":"seven"}""", "starts with", "\"even\"", false)]
    [InlineData("""{"n":"seven"}""", "ends with", "\"sev\"", false)]
    [InlineData("""{"n":"seven"}""", "in", "\"seven\"", false)]
    [InlineData("""{"n":"seven"}""", "not in", "\"seven\"", true)]
    [InlineData("""{"n":"seven"}""", "in", "[\"six\",\"eight\"]", false)]
    [InlineData("""{"n":"seven"}""", "not in", "[\"seven\"]", false)]
    [InlineData("""{"n":[]}""", "is empty", "null", true)]
    [InlineData("""{"n":[1]}""", "is empty", "null", false)]
    [InlineData("""{"n":{}}""", "is empty", "null", true)]
    [InlineData("""{"n":{"a":1}}""", "is empty", "null", false)]
    [InlineData("""{"n":0}""", "is empty", "null", false)]
    [InlineData("""{"n":"  "}""", "is not empty", "null", false)]
    [InlineData("""{"n":null}""", "is not empty", "null", false)]
    public void Each_operator__can_fail_as_well_as_pass__and_empty_means_no_items__no_fields_or_no_text(string item, string op, string value, bool expected)
    {
        var condition = Data.Parse($$"""{"key":"n","operator":"{{op}}","value":{{value}}}""");

        DataConditions.Matches(Data.Parse(item), condition).Should().Be(expected);
    }

    [Fact]
    public void A_condition_that_is_not_an_object_compares_the_value_with_nothing__and_conditions_that_are_not_a_list_let_everything_through()
    {
        DataConditions.Matches(Data.Json(""), Data.Json("not a condition")).Should().BeTrue("without an operator the test is '=', and an empty value equals nothing");
        DataConditions.Matches(Data.Json("x"), Data.Json("not a condition")).Should().BeFalse();
        DataConditions.Matches(Data.Json(new { n = 1 }), Data.Json(new { key = "n", @operator = 5 })).Should().BeFalse("an operator that is not text is '=', and 1 is not nothing");
        DataConditions.Matches(Data.Json(new { n = 1 }), Data.Json(new { key = "n.deeper", @operator = "is empty" })).Should().BeTrue("a path through a value that is not an object finds nothing");
        DataConditions.Matches(Data.Json(new { n = 1 }), Data.Json(new { all = true }), "and").Should().BeTrue();
        DataConditions.Operators.Should().Contain(["in", "not in", "is empty", "is not empty"]);
    }
}

/// <summary>List operations (WP-8.10, FR-AGT-025): filter, sort, take and deduplicate, with their edge cases.</summary>
[Trait("Category", "Unit")]
public sealed class ListOperationsNodeTests
{
    private static readonly JsonElement _items = Data.Parse("""[{"id":3,"tag":"b"},{"id":1,"tag":"a"},{"id":2,"tag":"b"},{"id":1,"tag":"a"}]""");

    private static IEnumerable<int> Ids(IReadOnlyList<JsonElement> items) => items.Select(item => item.GetProperty("id").GetInt32());

    [Fact]
    public void Sort__orders_by_a_field_or_by_value__either_way()
    {
        Ids(ListOperationsNodeFactory.Apply("sort", _items, Data.Json(new { key = "id" }))).Should().Equal(1, 1, 2, 3);
        Ids(ListOperationsNodeFactory.Apply("sort", _items, Data.Json(new { key = "id", order = "descending" }))).Should().Equal(3, 2, 1, 1);
        ListOperationsNodeFactory.Apply("sort", Data.Parse("""["pear","Apple","fig"]"""), Data.Json(new { })).Select(item => item.GetString()).Should().Equal("Apple", "fig", "pear");
    }

    [Fact]
    public void Take__the_first_or_last_n__and_more_than_there_are_gives_them_all()
    {
        Ids(ListOperationsNodeFactory.Apply("take", _items, Data.Json(new { count = 2 }))).Should().Equal(3, 1);
        Ids(ListOperationsNodeFactory.Apply("take", _items, Data.Json(new { count = 1, from = "last" }))).Should().Equal(1);
        ListOperationsNodeFactory.Apply("take", _items, Data.Json(new { count = 10 })).Should().HaveCount(4);
        ListOperationsNodeFactory.Apply("take", _items, Data.Json(new { count = 0 })).Should().BeEmpty();
    }

    [Fact]
    public void Deduplicate_and_filter__by_field_or_whole_item__and_a_value_that_is_not_a_list()
    {
        Ids(ListOperationsNodeFactory.Apply("deduplicate", _items, Data.Json(new { }))).Should().Equal(3, 1, 2);
        Ids(ListOperationsNodeFactory.Apply("deduplicate", _items, Data.Json(new { key = "tag" }))).Should().Equal(3, 1);
        Ids(ListOperationsNodeFactory.Apply("filter", _items, Data.Json(new { conditions = new[] { new { key = "tag", @operator = "=", value = "b" } } }))).Should().Equal(3, 2);
        ListOperationsNodeFactory.Apply("filter", Data.Json("one"), Data.Json(new { })).Should().ContainSingle();
        ListOperationsNodeFactory.Apply("sort", default, Data.Json(new { })).Should().BeEmpty();
        ListOperationsNodeFactory.Apply("spin", _items, Data.Json(new { })).Should().HaveCount(4);
    }
}

/// <summary>The document generator's writers (WP-8.10, FR-AGT-028): each format a file its parser opens.</summary>
[Trait("Category", "Unit")]
public sealed class DocumentGeneratorNodeTests
{
    private const string Content = "# Leave policy\nAnnual leave is twenty-five days (a year).\nAsk your manager first.";

    [Fact]
    public void A_pdf__opens_with_its_text_on_pages__long_lines_wrapped()
    {
        var document = DocumentWriters.Write("pdf", "Leave policy", Content + "\n" + string.Join('\n', Enumerable.Range(0, 70).Select(index => $"Line {index} " + new string('x', 120))));

        using var pdf = PdfDocument.Open(document.Content.ToArray());
        (document.Name, document.MediaType).Should().Be(("Leave policy.pdf", "application/pdf"));
        pdf.NumberOfPages.Should().BeGreaterThan(1);
        pdf.GetPage(1).Text.Should().Contain("Annual leave is twenty-five days (a year).");
    }

    [Fact]
    public void A_docx__opens_with_a_paragraph_per_line__the_heading_bold()
    {
        var document = DocumentWriters.Write("docx", "policy", Content);

        using var stream = new MemoryStream(document.Content.ToArray());
        using var word = WordprocessingDocument.Open(stream, isEditable: false);
        var paragraphs = word.MainDocumentPart!.Document!.Body!.Elements<DocumentFormat.OpenXml.Wordprocessing.Paragraph>().ToList();
        paragraphs.Select(paragraph => paragraph.InnerText).Should().Equal("Leave policy", "Annual leave is twenty-five days (a year).", "Ask your manager first.");
        paragraphs[0].Descendants<DocumentFormat.OpenXml.Wordprocessing.Bold>().Should().NotBeEmpty();
    }

    [Fact]
    public void An_xlsx__opens_with_the_rows__objects_under_a_header_and_numbers_as_numbers()
    {
        var rows = DocumentWriters.Rows(Data.Parse("""[{"name":"Dana","days":25},{"name":"Lee","days":20,"team":"ops"}]"""));
        var document = DocumentWriters.Write("xlsx", "leave", string.Empty, rows);

        using var stream = new MemoryStream(document.Content.ToArray());
        using var sheet = SpreadsheetDocument.Open(stream, isEditable: false);
        var cells = sheet.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<DocumentFormat.OpenXml.Spreadsheet.Row>()
            .Select(row => row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>().Select(cell => cell.InnerText).ToList()).ToList();
        cells.Should().HaveCount(3);
        cells[0].Should().Equal("name", "days", "team");
        cells[2].Should().Equal("Lee", "20", "ops");
        DocumentWriters.Rows(Data.Parse("""[["a",1],"b"]""")).Should().BeEquivalentTo(new[] { new[] { "a", "1" }, new[] { "b" } });
        DocumentWriters.Rows(Data.Parse("[]")).Should().BeNull();
    }

    [Fact]
    public void Html_markdown_and_text__carry_the_content__html_rendered_from_markdown_without_raw_html()
    {
        var html = Encoding.UTF8.GetString(DocumentWriters.Write("html", "p", Content + "\n<script>alert(1)</script>").Content.Span);

        html.Should().Contain("<h1").And.Contain("Leave policy</h1>").And.NotContain("<script>");
        Encoding.UTF8.GetString(DocumentWriters.Write("markdown", "p", Content).Content.Span).Should().Be(Content);
        DocumentWriters.Write("txt", "a/b:c", Content).Name.Should().Be("a_b_c.txt");
        DocumentWriters.Write("txt", " ", Content).Name.Should().Be("document.txt");
        FluentActions.Invoking(() => DocumentWriters.Write("odt", "p", Content)).Should().Throw<ArgumentOutOfRangeException>();
    }
}

public sealed class DataOperationsNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new DataOperationsNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { operation = "select", input = new { a = 1, b = 2 }, keys = new[] { "a" } });
}

public sealed class ListOperationsNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new ListOperationsNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { operation = "sort", items = new[] { 3, 1, 2 } });
}

[Trait("Category", "Conformance")]
public sealed class DataOperationsNodeConformance(DataOperationsNodeFixture fixture) : NodeFactoryConformanceTests<DataOperationsNodeFixture>(fixture), IClassFixture<DataOperationsNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class ListOperationsNodeConformance(ListOperationsNodeFixture fixture) : NodeFactoryConformanceTests<ListOperationsNodeFixture>(fixture), IClassFixture<ListOperationsNodeFixture>;

public sealed class DocumentGeneratorNodeFixture : FlowNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new DocumentGeneratorNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { format = "markdown", content = "# Notes" });
}

[Trait("Category", "Conformance")]
public sealed class DocumentGeneratorNodeConformance(DocumentGeneratorNodeFixture fixture) : NodeFactoryConformanceTests<DocumentGeneratorNodeFixture>(fixture), IClassFixture<DocumentGeneratorNodeFixture>;

/// <summary>The document generator in a run (WP-8.10): its content's references rendered, and the file kept as an attachment.</summary>
[Trait("Category", "Unit")]
public sealed class DocumentGeneratorRunTests
{
    [Fact]
    public async Task A_run__keeps_the_document_with_its_references_rendered__as_an_attachment()
    {
        var blobs = new Testing.Plugins.InMemoryBlobStore();
        await using var services = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<PrismRag.Abstractions.Storage.IBlobStore>(new Microsoft.Extensions.DependencyInjection.ServiceCollection(), blobs));
        var canvas = NodesHarness.Canvas(
            [NodesHarness.Begin(new { mode = "task" }), NodesHarness.Node("write", "document-generator", new { format = "txt", fileName = "letter", content = "Dear {{sys.query}}, your leave is approved." })],
            [NodesHarness.Edge("begin", "write")]);

        var run = await NodesHarness.RunAsync(canvas, new PrismRag.AI.Canvas.AgentRunInput { Query = "Dana" }, services: services);

        run.Failures.Should().BeEmpty();
        var file = run.Outputs("write").GetProperty("file");
        (file.GetProperty("name").GetString(), file.GetProperty("mediaType").GetString()).Should().Be(("letter.txt", "text/plain"));
        var attachment = run.Events.OfType<PrismRag.AI.Canvas.NodeAttachmentEvent>().Should().ContainSingle().Subject;
        attachment.BlobKey.Should().Be(file.GetProperty("blobKey").GetString());
        await using var stored = await blobs.OpenReadAsync(PrismRag.Abstractions.Storage.BlobKey.Parse(attachment.BlobKey), null, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(stored);
        (await reader.ReadToEndAsync(TestContext.Current.CancellationToken)).Should().Be("Dear Dana, your leave is approved.");
    }
}
