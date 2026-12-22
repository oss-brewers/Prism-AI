using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Indexing;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Unit")]
public sealed class ChunkOverrideApplierTests
{
    private static Chunk Chunk(string id, int ordinal, string text) => new() { Id = id, Kind = ChunkKind.Text, Ordinal = ordinal, Text = text, TokenCount = 3 };

    private static readonly Chunk[] _chunks = [Chunk("a", 0, "Alpha."), Chunk("b", 1, "Beta."), Chunk("c", 2, "Gamma.")];

    [Fact]
    public void No_changes__leave_the_chunks_as_they_are()
    {
        ChunkOverrideApplier.Apply(_chunks, []).Should().Equal(_chunks);
    }

    [Fact]
    public void A_deleted_chunk_goes__an_edited_one_takes_its_change__and_a_disabled_one_is_not_searched()
    {
        var applied = ChunkOverrideApplier.Apply(_chunks,
        [
            new ChunkOverrideDto("a", ChunkOverrideKinds.Delete, new ChunkPatch()),
            new ChunkOverrideDto("b", ChunkOverrideKinds.Edit, new ChunkPatch("Beta, edited by hand.", Keywords: ["beta"], Questions: ["What is beta?"], Tags: ["greek"])),
            new ChunkOverrideDto("c", ChunkOverrideKinds.Disable, new ChunkPatch()),
            new ChunkOverrideDto("c", ChunkOverrideKinds.Edit, new ChunkPatch(Keywords: ["gamma"])),
        ]);

        applied.Select(chunk => chunk.Id).Should().Equal("b", "c");
        applied[0].Text.Should().Be("Beta, edited by hand.");
        applied[0].TokenCount.Should().Be(ChunkOverrideApplier.TokenEstimate("Beta, edited by hand."));
        applied[0].Fields[IndexFields.Keywords].Should().BeEquivalentTo(new[] { "beta" });
        applied[0].Fields[IndexFields.Questions].Should().BeEquivalentTo(new[] { "What is beta?" });
        applied[0].Fields[IndexFields.Tags].Should().BeEquivalentTo(new[] { "greek" });
        applied[0].Fields[IndexFields.IsManual].Should().Be(true);
        applied[1].Text.Should().Be("Gamma.", "an edit that gives no text keeps the chunk's");
        applied[1].Fields["searchable"].Should().Be(false);
        applied[1].Fields[IndexFields.Keywords].Should().BeEquivalentTo(new[] { "gamma" });
        _chunks[1].Fields.Should().BeEmpty("the chunks given are not changed");
    }

    [Fact]
    public void A_chunk_added_by_hand__joins_at_its_place_or_after_the_last__and_may_be_disabled()
    {
        var applied = ChunkOverrideApplier.Apply(_chunks,
        [
            new ChunkOverrideDto("m1", ChunkOverrideKinds.Add, new ChunkPatch("Manual first.", Ordinal: 1)),
            new ChunkOverrideDto("m2", ChunkOverrideKinds.Add, new ChunkPatch("Manual last.", Keywords: ["manual"])),
            new ChunkOverrideDto("m2", ChunkOverrideKinds.Disable, new ChunkPatch()),
        ]);

        applied.Select(chunk => chunk.Id).Should().Equal("a", "b", "m1", "c", "m2");
        applied.Single(chunk => chunk.Id == "m2").Ordinal.Should().Be(3);
        applied.Single(chunk => chunk.Id == "m2").Fields["searchable"].Should().Be(false);
        applied.Single(chunk => chunk.Id == "m1").Fields[IndexFields.IsManual].Should().Be(true);
        ChunkOverrideApplier.Apply([], [new ChunkOverrideDto("m", ChunkOverrideKinds.Add, new ChunkPatch("Only."))]).Single().Ordinal.Should().Be(1);
        ChunkOverrideApplier.TokenEstimate(string.Empty).Should().Be(0);
    }
}

[Trait("Category", "Unit")]
public sealed class DocumentMetadataTests
{
    private static Chunk Chunk(int ordinal, string? metadata, bool searchable = true)
    {
        var chunk = new Chunk { Id = $"c{ordinal}", Kind = ChunkKind.Text, Ordinal = ordinal, Text = $"Chunk {ordinal}." };
        if (metadata is not null)
        {
            chunk.Fields[IndexFields.Metadata] = JsonDocument.Parse(metadata).RootElement.Clone();
        }

        if (!searchable)
        {
            chunk.Fields["searchable"] = false;
        }

        return chunk;
    }

    [Fact]
    public void The_generated_metadata__is_what_every_searched_chunk_carries_alike()
    {
        var common = IndexRecordMapper.CommonMetadata(
        [
            Chunk(0, """{"department":"Finance","year":2024,"row":1}"""),
            Chunk(1, """{"department":"Finance","year":2024,"row":2}"""),
            Chunk(2, """{"department":"Legal"}""", searchable: false),
        ]);

        common.Keys.Should().BeEquivalentTo("department", "year");
        common["year"].GetInt32().Should().Be(2024);
        IndexRecordMapper.CommonMetadata([Chunk(0, null), Chunk(1, """{"department":"Finance"}""")]).Should().BeEmpty();
        IndexRecordMapper.CommonMetadata([]).Should().BeEmpty();
    }

    [Fact]
    public void A_record__carries_its_chunks_id__whether_it_was_changed_by_hand__and_the_documents_metadata_under_its_own()
    {
        var document = new DocumentIndexContext(DocumentId.New(), WorkspaceId.New(), DatasetId.New(), "notes.txt", true, 1, "en", "m@i@p", 4, 1)
        {
            Metadata = new Dictionary<string, JsonElement> { ["department"] = JsonDocument.Parse("\"Finance\"").RootElement.Clone(), ["year"] = JsonDocument.Parse("2023").RootElement.Clone() },
        };
        var chunk = Chunk(0, """{"year":2024}""");
        chunk.Fields[IndexFields.IsManual] = true;

        var record = IndexRecordMapper.Map(chunk, [1, 0, 0, 0], document, 1, DateTimeOffset.UnixEpoch);
        var plain = IndexRecordMapper.Map(Chunk(1, null), [1, 0, 0, 0], document with { Metadata = new Dictionary<string, JsonElement>() }, 1, DateTimeOffset.UnixEpoch);

        record.Fields[IndexFields.ChunkId].Should().Be("c0");
        record.Fields[IndexFields.IsManual].Should().Be(true);
        var metadata = (JsonElement)record.Fields[IndexFields.Metadata]!;
        metadata.GetProperty("department").GetString().Should().Be("Finance");
        metadata.GetProperty("year").GetInt32().Should().Be(2024, "a chunk's own value of a field overrides the document's");
        plain.Fields[IndexFields.IsManual].Should().Be(false);
        plain.Fields.Should().NotContainKey(IndexFields.Metadata);
    }
}

[Trait("Category", "Component")]
public sealed class IndexerOverrideTests
{
    [Fact]
    public async Task An_index_rebuild__applies_the_documents_manual_changes_and_keeps_them__and_a_parse_drops_them()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("alpha\nbeta\n");
        await stages.IngestAsync(document);
        var first = await stages.RecordsAsync(document.Id);
        var target = first.First();
        var own = (string)target.Fields[IndexFields.ChunkId]!;
        stages.Harness.Documents.Overrides[document.Id] =
        [
            new ChunkOverrideDto(own, ChunkOverrideKinds.Edit, new ChunkPatch("Alpha, edited by hand.")),
            new ChunkOverrideDto("manual-1", ChunkOverrideKinds.Add, new ChunkPatch("Added by hand.")),
        ];

        await stages.IngestAsync(document, trigger: IngestionTriggers.Rebuild);
        var rebuilt = (await stages.RecordsAsync(document.Id)).Where(record => record.Generation == 2).ToList();
        await stages.IngestAsync(document);
        var reparsed = (await stages.RecordsAsync(document.Id)).Where(record => record.Generation == 3).ToList();

        rebuilt.Should().Contain(record => (string)record.Fields[IndexFields.Text]! == "Alpha, edited by hand." && (bool)record.Fields[IndexFields.IsManual]!);
        rebuilt.Should().Contain(record => (string)record.Fields[IndexFields.Text]! == "Added by hand." && (string)record.Fields[IndexFields.ChunkId]! == "manual-1");
        reparsed.Should().NotContain(record => (string)record.Fields[IndexFields.Text]! == "Alpha, edited by hand." || (string)record.Fields[IndexFields.Text]! == "Added by hand.");
        stages.Harness.Documents.Settled.Should().Equal((document.Id, 1, false), (document.Id, 2, true), (document.Id, 3, false));
        stages.Harness.Documents.Overrides.Should().NotContainKey(document.Id);
    }
}

/// <summary>
/// The manual changes over the lifecycle of a document (FR-CHK-006), end to end: an index rebuild applies them again and
/// keeps them, a parse drops them, and the count the re-parse warning shows follows.
/// </summary>
[Trait("Category", "Integration")]
public sealed class OverrideLifecycleTests
{
    private static async Task<JsonElement> DocumentAsync(IngestionApiHost host, Client.PrismRagClient owner, string document, int generation)
    {
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var (_, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents/{document}");
            if (body.GetProperty("activeGeneration").GetInt32() >= generation && body.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                return body;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"The document did not reach generation {generation}: {body}");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<List<string>> TextsAsync(Client.PrismRagClient owner, string path)
    {
        var (_, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"{path}/chunks?limit=100");
        return [.. body.GetProperty("items").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!)];
    }

    [Fact]
    public async Task Manual_changes__are_applied_again_by_a_rebuild__dropped_by_a_parse__and_counted_for_the_warning()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var document = (await host.UploadFilesAsync(owner, [("handbook.txt", System.Text.Encoding.UTF8.GetBytes("Leave is booked through the portal.\n"))]))["handbook.txt"];
        await DocumentAsync(host, owner, document, 1);
        var path = $"api/v1/datasets/{host.Dataset}/documents/{document}";
        var (_, chunks) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"{path}/chunks");
        var chunk = chunks.GetProperty("items").EnumerateArray().First().GetProperty("id").GetString();

        var (edited, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Patch, $"{path}/chunks/{chunk}", new { text = "Leave is booked with the zebracorn desk." });
        var (added, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"{path}/chunks", new { text = "Parking is free on Fridays." });
        var (_, warning) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"{path}/edits");
        await using (var scope = host.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(host.Team)))
        {
            var started = await scope.ServiceProvider.GetRequiredService<IIngestionService>().StartAsync(DatasetId.Parse(host.Dataset), new IngestionDocumentsRequest([DocumentId.Parse(document)]), IngestionTriggers.Rebuild, TestContext.Current.CancellationToken);
            started.IsSuccess.Should().BeTrue();
        }

        await DocumentAsync(host, owner, document, 2);
        var rebuilt = await TextsAsync(owner, path);
        var (_, kept) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"{path}/edits");
        var (parse, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:parse", new { documentIds = new[] { document } });
        await DocumentAsync(host, owner, document, 3);
        var reparsed = await TextsAsync(owner, path);
        var (_, dropped) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"{path}/edits");

        edited.Should().Be(HttpStatusCode.OK);
        added.Should().Be(HttpStatusCode.Created);
        warning.GetProperty("total").GetInt32().Should().Be(2);
        rebuilt.Should().Contain("Leave is booked with the zebracorn desk.").And.Contain("Parking is free on Fridays.");
        kept.GetProperty("total").GetInt32().Should().Be(2);
        parse.Should().Be(HttpStatusCode.Accepted);
        reparsed.Should().NotContain("Leave is booked with the zebracorn desk.").And.NotContain("Parking is free on Fridays.");
        dropped.GetProperty("total").GetInt32().Should().Be(0);
    }
}

[Trait("Category", "Component")]
public sealed class ChunkIndexerTests
{
    private static IndexRecord Record(IngestibleDocument document, object? text) => new()
    {
        Id = "manual",
        Workspace = WorkspaceId.New(),
        Dataset = document.Dataset,
        Document = document.Id,
        Fields = new Dictionary<string, object?> { [IndexFields.Text] = text, [IndexFields.Kind] = "text" },
    };

    [Fact]
    public async Task A_record__is_embedded_as_the_indexer_embeds__and_written_to_the_active_generation_only()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("alpha\nbeta\n");
        var unindexed = await stages.DocumentAsync("gamma\n", name: "other.txt");
        await stages.IngestAsync(document);
        var parsed = stages.Harness.Documents.StageResults[(document.Id, 1)].First(result => result.Contains("/stage/parse/", StringComparison.Ordinal));
        var ct = TestContext.Current.CancellationToken;

        var (vectors, again, none, written, empty, missing, unparsed, read, nonsense) = await stages.Harness.InAsync(async services =>
        {
            var indexer = services.GetRequiredService<IChunkIndexer>();
            var record = Record(document, JsonDocument.Parse("\"alpha, by hand\"").RootElement.Clone());
            return (
                await indexer.EmbedAsync(document.Id, [record, Record(document, 42)], null, ct),
                await indexer.EmbedAsync(document.Id, [record], document.EmbeddingModel, ct),
                await indexer.EmbedAsync(document.Id, [], null, ct),
                await indexer.WriteAsync(document.Id, [record with { Fields = new Dictionary<string, object?>(record.Fields) { [IndexFields.Text] = "alpha, by hand" } }], ct),
                await indexer.WriteAsync(document.Id, [], ct),
                await indexer.WriteAsync(DocumentId.New(), [record], ct),
                await indexer.WriteAsync(unindexed.Id, [record], ct),
                await indexer.ReadParsedAsync(parsed, ct),
                await indexer.ReadParsedAsync("not a key", ct));
        });
        var unknown = async () => await stages.Harness.InAsync(services => services.GetRequiredService<IChunkIndexer>().EmbedAsync(DocumentId.New(), [Record(document, "x")], null, ct));
        var badModel = async () => await stages.Harness.InAsync(services => services.GetRequiredService<IChunkIndexer>().EmbedAsync(document.Id, [Record(document, "x")], "not a model", ct));
        var records = await stages.RecordsAsync(document.Id);

        vectors.Should().HaveCount(2).And.OnlyContain(vector => vector.Length == stages.Harness.Documents.EmbeddingDimensions);
        again.Single().Should().Equal(vectors[0]);
        none.Should().BeEmpty();
        written.Should().BeTrue();
        empty.Should().BeTrue();
        missing.Should().BeFalse();
        unparsed.Should().BeFalse("a document without an active generation has no records to change");
        records.Should().Contain(record => record.Id == "manual" && record.Generation == 1);
        read!.Blocks.Should().NotBeEmpty();
        nonsense.Should().BeNull();
        await unknown.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>();
        await badModel.Should().ThrowAsync<PrismRag.Abstractions.Errors.PermanentPortException>();
    }
}
