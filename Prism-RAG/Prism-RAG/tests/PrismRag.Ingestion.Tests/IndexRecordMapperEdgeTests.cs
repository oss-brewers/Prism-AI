using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Ingestion.Indexing;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The record a chunk becomes (design document 02, section 5.2): the name of its kind, whether it is searched, its links
/// to its parent, its source and its readers, its share of the dataset's priority, and the rows of a Table document.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IndexRecordMapperEdgeTests
{
    private static readonly DocumentIndexContext _document = new(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "handbook.pdf", true, 2, "en", "m@i@p", 4, 1);

    private static Chunk Chunk(ChunkKind kind = ChunkKind.Text, int ordinal = 0) => new() { Id = $"c{ordinal}", Kind = kind, Ordinal = ordinal, Text = "Annual leave is 25 days.", TokenCount = 6 };

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static IndexRecord Map(Chunk chunk, DocumentIndexContext? document = null) => IndexRecordMapper.Map(chunk, [1, 0, 0, 0], document ?? _document, 3, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(ChunkKind.Text, "text")]
    [InlineData(ChunkKind.Table, "table")]
    [InlineData(ChunkKind.Figure, "figure")]
    [InlineData(ChunkKind.Child, "child")]
    [InlineData(ChunkKind.QuestionAnswer, "qa")]
    [InlineData(ChunkKind.Record, "record")]
    [InlineData(ChunkKind.Slide, "slide")]
    [InlineData(ChunkKind.Whole, "whole")]
    [InlineData(ChunkKind.Summary, "summary")]
    [InlineData(ChunkKind.TreeNode, "tree_node")]
    [InlineData(ChunkKind.Claim, "claim")]
    [InlineData((ChunkKind)99, "text")]
    public void A_kind__is_kept_by_its_name_that_never_changes(ChunkKind kind, string name) =>
        Map(Chunk(kind)).Fields[IndexFields.Kind].Should().Be(name);

    [Fact]
    public void A_chunk_that_is_not_searchable_or_of_a_disabled_document__is_not_available()
    {
        var plain = Chunk();
        var hidden = Chunk();
        hidden.Fields["searchable"] = false;
        var hiddenReadBack = Chunk();
        hiddenReadBack.Fields["searchable"] = Json("false");
        var searchable = Chunk();
        searchable.Fields["searchable"] = Json("true");

        Map(plain).Fields[IndexFields.Available].Should().Be(true);
        Map(hidden).Fields[IndexFields.Available].Should().Be(false);
        Map(hiddenReadBack).Fields[IndexFields.Available].Should().Be(false, "the field arrives as a JSON value when it was read back from a stage result");
        Map(searchable).Fields[IndexFields.Available].Should().Be(true);
        Map(plain, _document with { Enabled = false }).Fields[IndexFields.Available].Should().Be(false);
    }

    [Fact]
    public void A_chunk_changed_by_hand__is_marked_so_whether_the_flag_is_a_value_or_json()
    {
        var value = Chunk();
        value.Fields[IndexFields.IsManual] = true;
        var json = Chunk();
        json.Fields[IndexFields.IsManual] = Json("true");
        var other = Chunk();
        other.Fields[IndexFields.IsManual] = "yes";

        Map(value).Fields[IndexFields.IsManual].Should().Be(true);
        Map(json).Fields[IndexFields.IsManual].Should().Be(true);
        Map(other).Fields[IndexFields.IsManual].Should().Be(false);
    }

    [Fact]
    public void A_record__links_to_its_parent_in_the_same_generation__its_source__its_readers__its_positions_and_its_image()
    {
        var chunk = Chunk(ChunkKind.Child) with
        {
            ParentId = "parent",
            Positions = [new Position(0, new BoundingBox(1, 2, 3, 4))],
            ImageId = "img_1",
            Pages = [1, 2],
            HeadingPath = ["Leave", "Annual"],
        };
        var document = _document with { SourceUrl = new Uri("https://wiki.example.com/leave"), AclPrincipals = ["group:hr", "restricted"] };

        var record = Map(chunk, document);

        record.Fields[IndexFields.ParentId].Should().Be(IndexRecordMapper.RecordId("parent", 3));
        record.Fields[IndexFields.SourceUrl].Should().Be("https://wiki.example.com/leave");
        record.Fields[IndexFields.AclPrincipals].Should().BeEquivalentTo(new[] { "group:hr", "restricted" });
        ((JsonElement)record.Fields[IndexFields.Positions]!).GetArrayLength().Should().Be(1);
        record.Fields[IndexFields.ImageRef].Should().Be("img_1");
        record.Fields[IndexFields.Priority].Should().Be(2d);
        record.Id.Should().Be(IndexRecordMapper.RecordId("c0", 3)).And.NotBe(IndexRecordMapper.RecordId("c0", 4), "a generation being built never replaces a record of another");
        Map(Chunk()).Fields.Should().NotContainKeys(IndexFields.ParentId, IndexFields.SourceUrl, IndexFields.AclPrincipals, IndexFields.Positions, IndexFields.ImageRef);
    }

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.0, 0.0)]
    [InlineData(1.0, null)]
    [InlineData(1.5, null)]
    [InlineData(-0.1, null)]
    public void A_chunk_may_lower_its_share_of_the_priority__to_a_number_between_zero_and_one(double given, double? share)
    {
        var value = Chunk();
        value.Fields[IndexFields.Priority] = given;
        var json = Chunk();
        json.Fields[IndexFields.Priority] = Json(given.ToString(System.Globalization.CultureInfo.InvariantCulture));

        foreach (var record in new[] { Map(value), Map(json) })
        {
            if (share is { } expected)
            {
                record.Fields[IndexFields.Share].Should().Be(expected);
            }
            else
            {
                record.Fields.Should().NotContainKey(IndexFields.Share);
            }
        }
    }

    [Fact]
    public void A_share_that_is_not_a_number__is_ignored__and_the_enrichment_fields_are_carried_when_they_have_a_value()
    {
        var chunk = Chunk();
        chunk.Fields[IndexFields.Priority] = "half";
        chunk.Fields[IndexFields.Keywords] = new[] { "leave" };
        chunk.Fields[IndexFields.Summary] = null;
        chunk.Fields[IndexFields.Tags] = Json("""["hr"]""");

        var record = Map(chunk);

        record.Fields.Should().NotContainKey(IndexFields.Share);
        record.Fields[IndexFields.Keywords].Should().BeEquivalentTo(new[] { "leave" });
        record.Fields.Should().NotContainKey(IndexFields.Summary, "a field without a value is left out");
        record.Fields.Should().ContainKey(IndexFields.Tags);
    }

    [Fact]
    public void A_chunks_metadata_that_is_not_json__is_read_as_json__under_the_documents_own()
    {
        var chunk = Chunk();
        chunk.Fields[IndexFields.Metadata] = new Dictionary<string, object> { ["year"] = 2024 };
        var scalar = Chunk();
        scalar.Fields[IndexFields.Metadata] = Json("\"not an object\"");
        var document = _document with { Metadata = new Dictionary<string, JsonElement> { ["department"] = Json("\"Finance\""), ["year"] = Json("2023") } };

        var metadata = (JsonElement)Map(chunk, document).Fields[IndexFields.Metadata]!;
        var documentOnly = (JsonElement)Map(scalar, document).Fields[IndexFields.Metadata]!;

        metadata.GetProperty("year").GetInt32().Should().Be(2024);
        metadata.GetProperty("department").GetString().Should().Be("Finance");
        documentOnly.GetProperty("year").GetInt32().Should().Be(2023, "metadata that is not an object adds nothing");
    }

    [Fact]
    public void The_common_metadata__leaves_out_a_field_a_chunk_lacks_or_gives_another_value()
    {
        var first = Chunk(ordinal: 0);
        first.Fields[IndexFields.Metadata] = new Dictionary<string, object> { ["department"] = "Finance", ["year"] = 2024 };
        var second = Chunk(ordinal: 1);
        second.Fields[IndexFields.Metadata] = Json("""{"department":"Finance","year":2025}""");
        var hidden = Chunk(ordinal: 2);
        hidden.Fields["searchable"] = Json("false");
        hidden.Fields[IndexFields.Metadata] = Json("""{"department":"Legal"}""");

        var common = IndexRecordMapper.CommonMetadata([first, second, hidden]);

        common.Keys.Should().Equal("department");
        common["department"].GetString().Should().Be("Finance");
    }

    [Fact]
    public void The_rows_of_a_table_document__are_the_records_of_its_record_chunks_by_their_row_index()
    {
        var fromJson = Chunk(ChunkKind.Record, 0);
        fromJson.Fields["record"] = Json("""{"name":"Ada","team":"Core"}""");
        fromJson.Fields["rowIndex"] = Json("7");
        var fromValue = Chunk(ChunkKind.Record, 1);
        fromValue.Fields["record"] = new Dictionary<string, object> { ["name"] = "Grace" };
        fromValue.Fields["rowIndex"] = 3;
        var byOrdinal = Chunk(ChunkKind.Record, 5);
        byOrdinal.Fields["record"] = Json("""{"name":"Linus"}""");
        var withoutRecord = Chunk(ChunkKind.Record, 6);
        var notAnObject = Chunk(ChunkKind.Record, 8);
        notAnObject.Fields["record"] = Json("""["Ada"]""");
        var text = Chunk(ChunkKind.Text, 9);
        text.Fields["record"] = Json("""{"name":"Not a row"}""");

        var rows = IndexRecordMapper.Rows([fromJson, fromValue, byOrdinal, withoutRecord, notAnObject, text]);

        rows.Select(row => row.RowIndex).Should().Equal(7, 3, 5);
        rows[0].Fields["team"].GetString().Should().Be("Core");
        rows[1].Fields["name"].GetString().Should().Be("Grace");
        rows[2].Fields["name"].GetString().Should().Be("Linus");
    }

    [Fact]
    public void A_chunk_lacks_its_embedded_fields__only_when_none_of_them_has_text()
    {
        var empty = Chunk();
        empty.Fields["questions"] = new List<string> { " ", string.Empty };
        empty.Fields["summary"] = 42;
        var filled = Chunk();
        filled.Fields["questions"] = new List<string> { "How long is leave?" };

        ChunkEmbedder.LacksFields(empty, ["questions", "summary"]).Should().BeTrue("blank texts and values that are not text count as none");
        ChunkEmbedder.LacksFields(filled, ["questions", "summary"]).Should().BeFalse();
        ChunkEmbedder.LacksFields(empty, ["text", "questions"]).Should().BeFalse("the text is always there");
        ChunkEmbedder.LacksFields(empty, []).Should().BeFalse();
    }
}
