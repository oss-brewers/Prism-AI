using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;

namespace PrismRag.AI.Tests.Agents;

/// <summary>
/// The progress of agentic tool calls (FR-RET-053) whatever shape the model gave their arguments: absent, null, text,
/// JSON of another kind, a list, or a value of another type; and the neutral line when nothing names what is read.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AgenticProgressEdgeTests
{
    private static readonly AgenticProgressProjector _progress = new(new AgenticHandles());

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static string? Describe(string name, Dictionary<string, object?>? arguments) => _progress.Describe(new FunctionCallContent("c1", name, arguments));

    [Fact]
    public void A_call_without_arguments__is_described_with_neutral_words()
    {
        Describe("grep_chunks", null).Should().Be("Searching for “”");
        Describe("search_keyword_chunks", null).Should().Be("Searching for the question");
        Describe("list_chunks", null).Should().Be("Reading a document");
        Describe("navigate_structure", null).Should().Be("Looking through a document's outline");
        Describe("web_search", null).Should().Be("Searching the web for “”");
    }

    [Fact]
    public void A_pattern__is_read_from_text_json_or_any_value()
    {
        Describe("grep_chunks", new() { ["pattern"] = null }).Should().Be("Searching for “”");
        Describe("grep_chunks", new() { ["pattern"] = Json("\"warranty\"") }).Should().Be("Searching for “warranty”");
        Describe("grep_chunks", new() { ["pattern"] = Json("42") }).Should().Be("Searching for “42”");
        Describe("grep_chunks", new() { ["pattern"] = 7.5 }).Should().Be("Searching for “7.5”");
        Describe("grep_chunks", new() { ["pattern"] = "  padded  " }).Should().Be("Searching for “padded”");
    }

    [Fact]
    public void Queries__are_read_from_a_list_text_json_text_or_json_array_of_any_values()
    {
        Describe("search_semantic_chunks", new() { ["queries"] = null }).Should().Be("Searching for the question");
        Describe("search_semantic_chunks", new() { ["queries"] = "leave" }).Should().Be("Searching for “leave”");
        Describe("search_semantic_chunks", new() { ["queries"] = Json("\"leave\"") }).Should().Be("Searching for “leave”");
        Describe("search_semantic_chunks", new() { ["queries"] = Json("""["leave", 3]""") }).Should().Be("Searching for “leave”, “3”");
        Describe("search_semantic_chunks", new() { ["queries"] = new List<object?> { "leave", 2, null } }).Should().Be("Searching for “leave”, “2”, “”");
        Describe("search_semantic_chunks", new() { ["queries"] = Json("{}") }).Should().Be("Searching for the question", "an object is no list of queries");
        Describe("search_semantic_chunks", new() { ["queries"] = 12 }).Should().Be("Searching for the question");
    }

    [Fact]
    public void A_web_search__reads_its_queries_before_its_query()
    {
        Describe("web_search", new() { ["queries"] = Json("[]"), ["query"] = "law" }).Should().Be("Searching the web for “law”");
        Describe("web_search", new() { ["queries"] = new[] { "first", "second" }, ["query"] = "law" }).Should().Be("Searching the web for “first”, “second”");
    }

    [Fact]
    public void A_document_without_a_known_name__is_read_without_one()
    {
        var handles = new AgenticHandles();
        var unnamed = handles.Of(PrismRag.SharedKernel.Ids.DocumentId.New());
        var progress = new AgenticProgressProjector(handles);

        progress.Describe(new FunctionCallContent("c1", "list_chunks", new Dictionary<string, object?> { ["doc_id"] = unnamed })).Should().Be("Reading a document");
        progress.Describe(new FunctionCallContent("c1", "navigate_structure", new Dictionary<string, object?> { ["doc_id"] = Json($"\"{unnamed}\"") })).Should().Be("Looking through a document's outline");
    }

    [Theory]
    [InlineData("low", EffortLevel.Low)]
    [InlineData(" HIGH ", EffortLevel.High)]
    [InlineData("medium", EffortLevel.Medium)]
    [InlineData("extreme", null)]
    [InlineData(null, null)]
    public void An_effort_level__is_parsed_from_its_name(string? name, EffortLevel? level)
    {
        EffortBudget.Parse(name).Should().Be(level);
        if (level is { } parsed)
        {
            EffortBudget.Name(parsed).Should().BeEquivalentTo(name!.Trim());
        }
    }
}
