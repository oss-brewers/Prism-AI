using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>A document with an active generation of chunks, written as the indexer writes them, and retrieval over its dataset.</summary>
internal static class ChunkSeeds
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public sealed record Seeded(string Dataset, string Document, IReadOnlyList<string> Chunks);

    /// <summary>A dataset with one document whose first generation holds a chunk of each text.</summary>
    public static async Task<Seeded> SeedAsync(KnowledgeHost fixture, string stem, params string[] texts)
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, stem);
        using var response = await UploadAsync(owner, dataset, [($"{stem}.txt", Uploads.Text($"{stem} {IdFactory.System.NewGuid():N}"))]);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var document = (await Uploads.JsonAsync(response)).EnumerateArray().Single().GetProperty("id").GetString()!;
        var chunks = await InWorkspaceAsync(fixture, async services =>
        {
            var (datasetId, documentId) = (DatasetId.Parse(dataset), DocumentId.Parse(document));
            await services.GetRequiredService<ISearchIndexProvider>().EnsureCollectionAsync(ChunkCollection.Spec(64), Cancellation);
            var lifecycle = services.GetRequiredService<IDocumentLifecycle>();
            await lifecycle.BeginGenerationAsync(documentId, 1, "hash", Cancellation);
            await lifecycle.ActivateGenerationAsync(documentId, 1, new DocumentStats(1, texts.Length, texts.Length * 5L), [], Cancellation);
            var indexer = services.GetRequiredService<IChunkIndexer>();
            var records = texts.Select((text, ordinal) =>
            {
                var own = Chunk.ComputeId(documentId, ChunkKind.Text, ordinal, text);
                return new IndexRecord
                {
                    Id = indexer.RecordId(own, 1),
                    Workspace = WorkspaceId.Parse(fixture.Team),
                    Dataset = datasetId,
                    Document = documentId,
                    Generation = 1,
                    Fields = new Dictionary<string, object?>
                    {
                        [IndexFields.Kind] = "text",
                        [IndexFields.Ordinal] = ordinal,
                        [IndexFields.Text] = text,
                        [IndexFields.Title] = stem,
                        [IndexFields.Priority] = 1.0,
                        [IndexFields.Available] = true,
                        [IndexFields.TokenCount] = 5,
                        [IndexFields.Language] = "en",
                        [IndexFields.IsManual] = false,
                        [IndexFields.ChunkId] = own,
                    },
                };
            }).ToList();
            (await indexer.WriteAsync(documentId, records, Cancellation)).Should().BeTrue();
            return records.Select(record => record.Id).ToList();
        });
        return new Seeded(dataset, document, chunks);
    }

    public static async Task<T> InWorkspaceAsync<T>(KnowledgeHost fixture, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));
        return await work(scope.ServiceProvider);
    }

    /// <summary>The ids of the chunks retrieval finds for the question in the dataset, with no threshold.</summary>
    public static async Task<IReadOnlyList<string>> RetrieveAsync(KnowledgeHost fixture, string dataset, string question, object? metadataFilter = null)
    {
        using var owner = await fixture.OwnerAsync();
        var response = await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/retrieval", new { question, datasets = new[] { dataset }, settings = new { similarityThreshold = 0.0, metadataFilter } });
        return [.. response.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("id").GetString()!)];
    }

    /// <summary>The record of a chunk as the index holds it.</summary>
    public static Task<IndexRecord?> RecordAsync(KnowledgeHost fixture, Seeded seeded, string chunk) =>
        InWorkspaceAsync(fixture, services => services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(64))
            .GetAsync(new IndexScope(WorkspaceId.Parse(fixture.Team), DatasetId.Parse(seeded.Dataset)), chunk, FieldSelection.All, Cancellation));

    public static string Path(Seeded seeded) => $"api/v1/datasets/{seeded.Dataset}/documents/{seeded.Document}";
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class UpdateChunkTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task Edited_text__is_searchable_within_five_seconds__with_its_keywords_and_questions__and_the_edit_is_recorded()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Edit", "Leave is booked through the portal.", "Expenses are claimed monthly.");
        using var owner = await fixture.OwnerAsync();
        var clock = Stopwatch.StartNew();

        var edited = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { text = "Leave is booked with the zebracorn desk.", keywords = new[] { "zebracorn", " " }, questions = new[] { "Who books leave?" }, tags = new[] { "hr" } });
        var found = await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "zebracorn");
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        found.Should().Contain(seeded.Chunks[0]);
        edited.GetProperty("text").GetString().Should().Be("Leave is booked with the zebracorn desk.");
        edited.GetProperty("keywords").EnumerateArray().Select(item => item.GetString()).Should().Equal("zebracorn");
        edited.GetProperty("questions").EnumerateArray().Single().GetString().Should().Be("Who books leave?");
        edited.GetProperty("manual").GetBoolean().Should().BeTrue();
        var record = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);
        record!.Fields[IndexFields.Tags].Should().NotBeNull();
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");
        summary.GetProperty("edited").GetInt32().Should().Be(1);
        summary.GetProperty("total").GetInt32().Should().Be(1);

        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { questions = new[] { "Where is leave booked?" } });
        var change = await Uploads.InWorkspaceAsync(fixture, context => context.ChunkOverrides.AsNoTracking().SingleAsync(row => row.DocumentId == DocumentId.Parse(seeded.Document), TestContext.Current.CancellationToken));
        change.Kind.Should().Be(ChunkOverrideKinds.Edit);
        change.Patch.Text.Should().Be("Leave is booked with the zebracorn desk.", "a later edit merges into the one before");
        change.Patch.Questions.Should().Equal("Where is leave booked?");
    }

    [Fact]
    public async Task A_chunk_of_another_document__an_empty_change__and_a_document_without_chunks__are_refused()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Refuse", "One chunk.");
        var other = await ChunkSeeds.SeedAsync(fixture, "Other", "Another chunk.");
        using var owner = await fixture.OwnerAsync();
        var bare = await Uploads.DatasetAsync(fixture, "Bare");
        using var upload = await UploadAsync(owner, bare, [("bare.txt", Uploads.Text($"bare {IdFactory.System.NewGuid():N}"))]);
        var unparsed = (await Uploads.JsonAsync(upload)).EnumerateArray().Single().GetProperty("id").GetString();

        using var foreign = await SendRawAsync(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{other.Chunks[0]}", new { text = "x" });
        using var empty = await SendRawAsync(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { });
        using var blank = await SendRawAsync(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { text = "   " });
        using var tooMany = await SendRawAsync(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { keywords = Enumerable.Range(0, 65).Select(index => $"k{index}").ToArray() });
        using var noChunks = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{bare}/documents/{unparsed}/chunks/x", new { text = "x" });
        using var noDocument = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/documents/{DocumentId.New()}/chunks/x", new { text = "x" });

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        noChunks.StatusCode.Should().Be(HttpStatusCode.Conflict);
        noDocument.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class AddDeleteChunkTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task A_manual_chunk__is_retrievable__after_the_last__and_the_same_text_at_the_same_place_is_a_conflict()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Add", "The office opens at nine.", "The office closes at five.");
        using var owner = await fixture.OwnerAsync();

        var added = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks", new { text = "A quokka greets visitors at reception.", keywords = new[] { "quokka" } }, HttpStatusCode.Created);
        using var again = await SendRawAsync(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks", new { text = "A quokka greets visitors at reception.", ordinal = 2 });
        using var blank = await SendRawAsync(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks", new { text = "" });
        using var negative = await SendRawAsync(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks", new { text = "Somewhere.", ordinal = -1 });
        var id = added.GetProperty("id").GetString()!;
        var found = await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "quokka");
        var listed = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks");
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");

        found.Should().Contain(id);
        added.GetProperty("ordinal").GetInt32().Should().Be(2);
        added.GetProperty("manual").GetBoolean().Should().BeTrue();
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        negative.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(seeded.Chunks[0], seeded.Chunks[1], id);
        summary.GetProperty("added").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_deleted_chunk__is_not_retrievable__and_a_deleted_manual_chunk_leaves_no_trace()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Delete", "The wombat archive is in the basement.", "The canteen serves lunch.");
        using var owner = await fixture.OwnerAsync();
        (await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "wombat")).Should().Contain(seeded.Chunks[0]);
        var manual = (await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks", new { text = "Parking is free." }, HttpStatusCode.Created)).GetProperty("id").GetString();

        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", expected: HttpStatusCode.NoContent);
        using var again = await SendRawAsync(owner, HttpMethod.Delete, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}");
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"{ChunkSeeds.Path(seeded)}/chunks/{manual}", expected: HttpStatusCode.NoContent);
        var found = await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "wombat");
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");

        found.Should().NotContain(seeded.Chunks[0]);
        again.StatusCode.Should().Be(HttpStatusCode.NotFound);
        summary.GetProperty("deleted").GetInt32().Should().Be(1);
        summary.GetProperty("added").GetInt32().Should().Be(0);
        summary.GetProperty("total").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_bulk_delete__reports_each_chunk_it_could_not_delete()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Bulk", "First.", "Second.", "Third.");
        using var owner = await fixture.OwnerAsync();

        var batch = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks:batch", new { action = "delete", chunkIds = new[] { seeded.Chunks[0], seeded.Chunks[2], "missing" } });
        using var badAction = await SendRawAsync(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks:batch", new { action = "archive", chunkIds = new[] { seeded.Chunks[1] } });
        using var none = await SendRawAsync(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks:batch", new { action = "delete", chunkIds = Array.Empty<string>() });
        var listed = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks");

        batch.GetProperty("affected").GetInt32().Should().Be(2);
        var failure = batch.GetProperty("failures").EnumerateArray().Single();
        failure.GetProperty("id").GetString().Should().Be("missing");
        failure.GetProperty("code").GetString().Should().Be(ChunkErrorCodes.NotFound);
        badAction.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(seeded.Chunks[1]);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class AvailabilityTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task A_disabled_chunk__yields_no_hits__and_is_still_listed_with_the_filter()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Disable", "The platypus lab is on floor two.", "The library is on floor three.");
        using var owner = await fixture.OwnerAsync();

        var disabled = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { available = false });
        var found = await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "platypus");
        var off = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks?available=false");
        var on = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks?available=true");
        var all = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks");
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");

        disabled.GetProperty("available").GetBoolean().Should().BeFalse();
        found.Should().NotContain(seeded.Chunks[0]);
        off.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(seeded.Chunks[0]);
        on.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(seeded.Chunks[1]);
        all.GetProperty("items").GetArrayLength().Should().Be(2);
        summary.GetProperty("disabled").GetInt32().Should().Be(1);

        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{ChunkSeeds.Path(seeded)}/chunks/{seeded.Chunks[0]}", new { available = true });
        (await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "platypus")).Should().Contain(seeded.Chunks[0]);
        (await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits")).GetProperty("disabled").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_bulk_toggle__disables_and_enables_every_chunk_named()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Toggle", "One.", "Two.", "Three.");
        using var owner = await fixture.OwnerAsync();

        var off = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks:batch", new { action = "disable", chunkIds = new[] { seeded.Chunks[0], seeded.Chunks[1] } });
        var disabled = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks?available=false");
        var afterOff = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");
        await SendAsync<JsonElement>(owner, HttpMethod.Post, $"{ChunkSeeds.Path(seeded)}/chunks:batch", new { action = "enable", chunkIds = seeded.Chunks });
        var enabled = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/chunks?available=false");
        var afterOn = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{ChunkSeeds.Path(seeded)}/edits");

        off.GetProperty("affected").GetInt32().Should().Be(2);
        disabled.GetProperty("items").GetArrayLength().Should().Be(2);
        afterOff.GetProperty("disabled").GetInt32().Should().Be(2);
        enabled.GetProperty("items").GetArrayLength().Should().Be(0);
        afterOn.GetProperty("disabled").GetInt32().Should().Be(0);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class MetadataFieldCatalogTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static async Task ConfigureAsync(Client.PrismRagClient owner, string dataset)
    {
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}");
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{dataset}", new { enrichment = new { metadataFields = new[] { new { name = "department", type = "text", description = "The department" } } } }, ifMatch: tagged.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task The_summary__is_the_union_of_configured_and_held_fields__with_their_counts()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Union", "A report.");
        using var owner = await fixture.OwnerAsync();
        await ConfigureAsync(owner, seeded.Dataset);
        using var upload = await UploadAsync(owner, seeded.Dataset, [("second.txt", Uploads.Text($"second {IdFactory.System.NewGuid():N}"))]);
        var second = (await Uploads.JsonAsync(upload)).EnumerateArray().Single().GetProperty("id").GetString()!;

        var updated = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { seeded.Document, second, DocumentId.New().ToString() }, set = new { department = "Finance" } });
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { second }, set = new { year = 2024 } });
        using var bad = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { second }, set = new { year = 1 }, remove = new[] { "year" } });
        using var nothing = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { second } });
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}/metadata");
        var document = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}/documents/{second}");

        updated.GetProperty("affected").GetInt32().Should().Be(2);
        updated.GetProperty("notFound").GetArrayLength().Should().Be(1);
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nothing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        summary.GetProperty("documents").GetInt32().Should().Be(2);
        var fields = summary.GetProperty("fields").EnumerateArray().ToDictionary(field => field.GetProperty("name").GetString()!);
        fields["department"].GetProperty("configured").GetBoolean().Should().BeTrue();
        fields["department"].GetProperty("documents").GetInt32().Should().Be(2);
        fields["department"].GetProperty("values").EnumerateArray().Single().GetProperty("count").GetInt32().Should().Be(2);
        fields["year"].GetProperty("configured").GetBoolean().Should().BeFalse();
        fields["year"].GetProperty("type").GetString().Should().Be("number");
        fields["year"].GetProperty("documents").GetInt32().Should().Be(1);
        document.GetProperty("metadata").GetProperty("year").GetInt32().Should().Be(2024);
    }

    [Fact]
    public async Task A_field_not_configured__takes_the_type_of_its_values__a_list_counts_each_item__and_built_in_fields_keep_their_names()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Types", "A note.");
        using var owner = await fixture.OwnerAsync();
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}", new { enrichment = new { builtInMetadata = new[] { "file_name" }, metadataFields = new[] { new { name = "team", type = "text" } } } }, ifMatch: tagged.Headers.ETag!.Tag);
        using var upload = await UploadAsync(owner, seeded.Dataset, [("other.txt", Uploads.Text($"other {IdFactory.System.NewGuid():N}"))]);
        var other = (await Uploads.JsonAsync(upload)).EnumerateArray().Single().GetProperty("id").GetString()!;
        var path = $"api/v1/datasets/{seeded.Dataset}/metadata";

        await SendAsync<JsonElement>(owner, HttpMethod.Patch, path, new { documentIds = new[] { seeded.Document }, set = new { flag = true, tags = new[] { "a", "b" }, when = "2024-05-01", mixed = 2, empty = (string?)null } });
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, path, new { documentIds = new[] { other }, set = new { flag = false, tags = new[] { "a" }, when = "2025-01-31", mixed = "two" } });
        var summary = await SendAsync<JsonElement>(owner, HttpMethod.Get, path);
        using var badName = await SendRawAsync(owner, HttpMethod.Patch, path, new { documentIds = new[] { other }, set = new Dictionary<string, object> { ["no-dashes"] = 1 } });
        using var renameBuiltIn = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/fields/file_name", new { name = "file" });
        using var badRename = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/fields/tags", new { name = "9tags" });
        using var takenRename = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/fields/tags", new { name = "flag" });
        using var unknown = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/fields/nowhere", new { name = "somewhere" });
        var retyped = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{path}/fields/team", new { type = "list", values = new[] { "red", "blue" } });
        using var badType = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/fields/team", new { type = "colour" });
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"{path}/fields/file_name", expected: HttpStatusCode.NoContent);
        var dataset = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");

        var fields = summary.GetProperty("fields").EnumerateArray().ToDictionary(field => field.GetProperty("name").GetString()!);
        fields["flag"].GetProperty("type").GetString().Should().Be("boolean");
        fields["tags"].GetProperty("type").GetString().Should().Be("list");
        fields["tags"].GetProperty("values").EnumerateArray().Select(value => (value.GetProperty("value").GetString(), value.GetProperty("count").GetInt32())).Should().Equal(("a", 2), ("b", 1));
        fields["when"].GetProperty("type").GetString().Should().Be("date");
        fields["mixed"].GetProperty("type").GetString().Should().Be("text");
        fields["empty"].GetProperty("documents").GetInt32().Should().Be(0);
        fields["file_name"].GetProperty("configured").GetBoolean().Should().BeTrue();
        fields["file_name"].GetProperty("type").GetString().Should().Be("text");
        fields["team"].GetProperty("configured").GetBoolean().Should().BeTrue();
        badName.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renameBuiltIn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        badRename.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        takenRename.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        retyped.GetProperty("fields").EnumerateArray().Single(field => field.GetProperty("name").GetString() == "team").GetProperty("type").GetString().Should().Be("list");
        badType.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        dataset.GetRawText().Should().NotContain("file_name");
    }

    [Fact]
    public async Task A_bulk_update__changes_the_documents_and_the_filterable_fields_of_their_chunks()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Filter", "The budget of the quarter.", "The plan of the year.");
        using var owner = await fixture.OwnerAsync();
        await ConfigureAsync(owner, seeded.Dataset);
        var filter = new { mode = "manual", conditions = new[] { new { key = "department", @operator = "=", value = "Legal" } } };
        (await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "budget", filter)).Should().BeEmpty();

        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { seeded.Document }, set = new { department = "Legal" } });
        var record = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[1]);
        var found = await ChunkSeeds.RetrieveAsync(fixture, seeded.Dataset, "budget", filter);

        JsonSerializer.SerializeToElement(record!.Fields[IndexFields.Metadata]).GetProperty("department").GetString().Should().Be("Legal");
        found.Should().Contain(seeded.Chunks[0]);
    }

    [Fact]
    public async Task A_renamed_field__moves_in_documents_and_chunks__a_deleted_one_goes__and_an_unknown_one_is_not_found()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Rename", "A memo.");
        using var owner = await fixture.OwnerAsync();
        await ConfigureAsync(owner, seeded.Dataset);
        await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}/metadata", new { documentIds = new[] { seeded.Document }, set = new { department = "Sales", region = "North" } });
        var path = $"api/v1/datasets/{seeded.Dataset}/metadata/fields";

        var added = await SendAsync<JsonElement>(owner, HttpMethod.Post, path, new { name = "audience", type = "list" }, HttpStatusCode.Created);
        using var duplicate = await SendRawAsync(owner, HttpMethod.Post, path, new { name = "audience", type = "list" });
        var renamed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"{path}/department", new { name = "unit", description = "The unit" });
        using var builtIn = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/unit", new { name = "file_name" });
        using var typeOfHeld = await SendRawAsync(owner, HttpMethod.Patch, $"{path}/region", new { type = "number" });
        var afterRename = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"{path}/region", expected: HttpStatusCode.NoContent);
        using var unknown = await SendRawAsync(owner, HttpMethod.Delete, $"{path}/nowhere");
        var afterDelete = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);
        var document = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}/documents/{seeded.Document}");
        var dataset = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");

        added.GetProperty("configured").GetBoolean().Should().BeTrue();
        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renamed.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("name").GetString()).Should().Contain("unit").And.NotContain("department");
        builtIn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        typeOfHeld.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        JsonSerializer.SerializeToElement(afterRename!.Fields[IndexFields.Metadata]).GetProperty("unit").GetString().Should().Be("Sales");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var metadata = JsonSerializer.SerializeToElement(afterDelete!.Fields[IndexFields.Metadata]);
        metadata.TryGetProperty("region", out _).Should().BeFalse();
        metadata.TryGetProperty("unit", out _).Should().BeTrue();
        document.GetProperty("metadata").TryGetProperty("region", out _).Should().BeFalse();
        dataset.GetRawText().Should().Contain("\"unit\"").And.Contain("\"audience\"").And.NotContain("\"department\"");
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ChangeEmbeddingModelTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A second embedding model of the dataset's width on the team's instance, which embeds as the first does.
    private static async Task<string> TwinModelAsync(Client.PrismRagClient owner)
    {
        var instance = (await SendAsync<JsonElement>(owner, HttpMethod.Get, "api/v1/provider-instances")).EnumerateArray().Single(item => item.GetProperty("name").GetString() == Instance).GetProperty("id").GetString();
        var model = $"twin-{IdFactory.System.NewGuid():N}"[..16];
        await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance}/models", new { name = model, capabilities = new[] { "embedding" }, contextWindow = 512, embeddingDimensions = 64 }, HttpStatusCode.Created);
        return $"{model}@{Instance}@{ScriptedModelProvider.ProviderId}";
    }

    [Fact]
    public async Task An_incompatible_change__is_refused__and_the_previous_model_kept()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Incompatible", "Alpha.", "Beta.");
        using var owner = await fixture.OwnerAsync();
        var twin = await TwinModelAsync(owner);

        // Vectors no embedding of the texts gives: the check finds the model far from them.
        await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var index = services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(64));
            var scope = new IndexScope(WorkspaceId.Parse(fixture.Team), DatasetId.Parse(seeded.Dataset));
            foreach (var chunk in seeded.Chunks)
            {
                var record = await index.GetAsync(scope, chunk, FieldSelection.All, Cancellation);
                var vector = new float[64];
                vector[0] = 1;
                await index.UpsertAsync([record! with { Vector = vector }], Cancellation);
            }

            return true;
        });
        var check = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/datasets/{seeded.Dataset}/embedding-model:check", new { model = twin });
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");
        using var refused = await SendRawAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}", new { embeddingModel = twin }, tagged.Headers.ETag!.Tag);
        var dataset = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");

        check.GetProperty("compatible").GetBoolean().Should().BeFalse();
        check.GetProperty("sampled").GetInt32().Should().Be(2);
        check.GetProperty("meanSimilarity").GetDouble().Should().BeLessThan(0.9);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        dataset.GetProperty("embeddingModel").GetString().Should().Be(EmbeddingModel);
    }

    [Fact]
    public async Task A_compatible_change__is_saved_without_embedding_the_chunks_again()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Compatible", "Gamma rays.", "Delta waves.");
        using var owner = await fixture.OwnerAsync();
        var twin = await TwinModelAsync(owner);
        var before = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);

        var check = await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/datasets/{seeded.Dataset}/embedding-model:check", new { model = twin });
        using var tagged = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{seeded.Dataset}");
        var changed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, $"api/v1/datasets/{seeded.Dataset}", new { embeddingModel = twin }, ifMatch: tagged.Headers.ETag!.Tag);
        var after = await ChunkSeeds.RecordAsync(fixture, seeded, seeded.Chunks[0]);
        using var unknown = await SendRawAsync(owner, HttpMethod.Post, $"api/v1/datasets/{seeded.Dataset}/embedding-model:check", new { model = "nonsense" });

        check.GetProperty("compatible").GetBoolean().Should().BeTrue();
        check.GetProperty("meanSimilarity").GetDouble().Should().BeGreaterThan(0.99);
        changed.GetProperty("embeddingModel").GetString().Should().Be(twin);
        after!.Vector.ToArray().Should().Equal(before!.Vector.ToArray());
        ((int)unknown.StatusCode).Should().BeInRange(400, 499);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ParsedViewTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_parsed_view__gives_the_blocks_of_the_active_generation_with_their_kinds_and_positions()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, "Parsed");
        using var upload = await UploadAsync(owner, dataset, [("parsed.txt", Uploads.Text($"parsed {IdFactory.System.NewGuid():N}"))]);
        var document = DocumentId.Parse((await Uploads.JsonAsync(upload)).EnumerateArray().Single().GetProperty("id").GetString()!);
        using var before = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/parsed");
        var parsed = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "txt", ParserId = "text.plain", PageCount = 1 },
            Blocks =
            [
                new HeadingBlock(1, "Leave") { Order = 0, Position = new Position(0, new BoundingBox(10, 20, 200, 40)) },
                new ParagraphBlock("Twenty-five days.") { Order = 1, Position = new Position(0, new BoundingBox(10, 50, 300, 90)) },
                new ListItemBlock(2, false, "Carry-over") { Order = 2 },
            ],
        };
        var key = BlobKey.StageResult(WorkspaceId.Parse(fixture.Team), document, "parse", "k1", "parsed.json");
        await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            // As the parser stage stores its result: compressed, after the SHA-256 of the content.
            var content = ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed);
            using var compressed = new MemoryStream();
            await using (var brotli = new BrotliStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                await brotli.WriteAsync(SHA256.HashData(content), Cancellation);
                await brotli.WriteAsync(content, Cancellation);
            }

            compressed.Position = 0;
            await services.GetRequiredService<IBlobStore>().PutAsync(key, compressed, new BlobPutOptions(), Cancellation);
            var lifecycle = services.GetRequiredService<IDocumentLifecycle>();
            await lifecycle.BeginGenerationAsync(document, 1, "hash", Cancellation);
            return await lifecycle.ActivateGenerationAsync(document, 1, new DocumentStats(1, 0, 0), [key.ToString()], Cancellation);
        });

        var view = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/parsed");

        before.StatusCode.Should().Be(HttpStatusCode.NotFound);
        view.GetProperty("generation").GetInt32().Should().Be(1);
        view.GetProperty("parserId").GetString().Should().Be("text.plain");
        var blocks = view.GetProperty("blocks").EnumerateArray().ToList();
        blocks.Select(block => block.GetProperty("kind").GetString()).Should().Equal("heading", "paragraph", "listItem");
        blocks[0].GetProperty("level").GetInt32().Should().Be(1);
        blocks[1].GetProperty("page").GetInt32().Should().Be(0);
        blocks[1].GetProperty("box").EnumerateArray().Select(value => value.GetDouble()).Should().Equal(10, 50, 300, 90);
        blocks[2].GetProperty("box").ValueKind.Should().Be(JsonValueKind.Null);
        blocks[2].GetProperty("level").GetInt32().Should().Be(2);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DocumentOverrideTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    [Fact]
    public async Task A_documents_own_parser_settings__apply_to_it_alone__and_clear()
    {
        var seeded = await ChunkSeeds.SeedAsync(fixture, "Override", "Text.");
        using var owner = await fixture.OwnerAsync();
        using var upload = await UploadAsync(owner, seeded.Dataset, [("plain.txt", Uploads.Text($"plain {IdFactory.System.NewGuid():N}"))]);
        var plain = DocumentId.Parse((await Uploads.JsonAsync(upload)).EnumerateArray().Single().GetProperty("id").GetString()!);

        var changed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, ChunkSeeds.Path(seeded), new { overrides = new { pageRanges = "2-4", ocr = false } });
        using var bad = await SendRawAsync(owner, HttpMethod.Patch, ChunkSeeds.Path(seeded), new { overrides = new { pageRanges = "4-2" } });
        var (own, other) = await ChunkSeeds.InWorkspaceAsync(fixture, async services =>
        {
            var lifecycle = services.GetRequiredService<IDocumentLifecycle>();
            return ((await lifecycle.FindAsync(DocumentId.Parse(seeded.Document), TestContext.Current.CancellationToken))!, (await lifecycle.FindAsync(plain, TestContext.Current.CancellationToken))!);
        });
        var cleared = await SendAsync<JsonElement>(owner, HttpMethod.Patch, ChunkSeeds.Path(seeded), new { overrides = new { } });

        changed.GetProperty("overrides").GetProperty("pageRanges").GetString().Should().Be("2-4");
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        own.ParsingMode.Parser.PageRanges.Should().Be("2-4");
        own.ParsingMode.Parser.Ocr.Should().BeFalse();
        other.ParsingMode.Parser.PageRanges.Should().BeNull();
        cleared.GetProperty("overrides").ValueKind.Should().Be(JsonValueKind.Null);
    }
}

[Trait("Category", "Unit")]
public sealed class ParsedBlockViewTests
{
    [Fact]
    public void Each_kind_of_block__shows_its_text__and_a_heading_or_list_item_its_level()
    {
        Block[] blocks =
        [
            new TableBlock("<table/>", [new TableCell(1, 0, "Bob"), new TableCell(0, 1, "Age"), new TableCell(0, 0, "Name"), new TableCell(1, 1, "41")], "People") { Order = 0 },
            new FigureBlock("img1", "A chart", null, "Q1 Q2") { Order = 1 },
            new FormulaBlock("E=mc^2") { Order = 2 },
            new FormulaBlock("x^2", "x squared") { Order = 3 },
            new CodeBlock("csharp", "var x = 1;") { Order = 4 },
            new HeaderFooterBlock(true, "Page header") { Order = 5 },
            new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(2), "Ada", "Welcome.") { Order = 6 },
            new RecordBlock(new Dictionary<string, string?> { ["Name"] = "Bob", ["Age"] = "41" }, 0) { Order = 7 },
        ];

        var views = blocks.Select(ChunkEditor.BlockView).ToList();

        views.Select(view => view.Kind).Should().Equal("table", "figure", "formula", "formula", "code", "headerFooter", "mediaSegment", "record");
        views[0].Text.Should().Be("People\nName\tAge\nBob\t41");
        views[1].Text.Should().Be("A chart\nQ1 Q2");
        views[2].Text.Should().Be("E=mc^2");
        views[3].Text.Should().Be("x squared");
        views[7].Text.Should().Be("Name: Bob\nAge: 41");
        views.Should().OnlyContain(view => view.Level == null && view.Page == null && view.Box == null);
        ChunkEditor.TokenEstimate(string.Empty).Should().Be(0);
        ChunkEditor.TokenEstimate("abcde").Should().Be(2);
    }
}

[Trait("Category", "Unit")]
public sealed class EmbeddingCompatibilityCheckerTests
{
    private const string Model = "m@i@p";

    [Fact]
    public void Equal_dimensions_and_a_mean_similarity_of_at_least_0_90__pass()
    {
        var verdict = EmbeddingCompatibilityChecker.Judge(Model, 10, 64, 64, [0.95, 0.9, 0.86]);

        verdict.Compatible.Should().BeTrue();
        verdict.Sampled.Should().Be(3);
        verdict.MeanSimilarity.Should().BeApproximately(0.9033, 0.0001);
    }

    [Fact]
    public void Different_dimensions__fail_without_a_sample()
    {
        var verdict = EmbeddingCompatibilityChecker.Judge(Model, 10, 64, 128, []);

        verdict.Compatible.Should().BeFalse();
        verdict.Reason.Should().Contain("128 dimensions");
    }

    [Fact]
    public void A_mean_similarity_of_0_85__fails()
    {
        var verdict = EmbeddingCompatibilityChecker.Judge(Model, 10, 64, 64, [0.85, 0.85]);

        verdict.Compatible.Should().BeFalse();
        verdict.Reason.Should().Contain("0.850");
    }

    [Fact]
    public void An_empty_dataset__or_one_without_stored_vectors__passes_trivially()
    {
        EmbeddingCompatibilityChecker.Judge(Model, 0, 64, 128, []).Compatible.Should().BeTrue("a dataset without chunks changes freely, whatever the width");
        EmbeddingCompatibilityChecker.Judge(Model, 4, 64, 64, []).Compatible.Should().BeTrue();
    }

    [Fact]
    public void The_cosine__of_vectors_is_their_angle__and_zero_for_vectors_of_no_length_or_other_widths()
    {
        EmbeddingCompatibilityChecker.Cosine([1, 0], [1, 0]).Should().BeApproximately(1, 1e-9);
        EmbeddingCompatibilityChecker.Cosine([1, 0], [0, 1]).Should().BeApproximately(0, 1e-9);
        EmbeddingCompatibilityChecker.Cosine([1, 1], [2, 2]).Should().BeApproximately(1, 1e-9);
        EmbeddingCompatibilityChecker.Cosine([0, 0], [1, 1]).Should().Be(0);
        EmbeddingCompatibilityChecker.Cosine([1], [1, 1]).Should().Be(0);
        EmbeddingCompatibilityChecker.Cosine([], []).Should().Be(0);
    }
}
