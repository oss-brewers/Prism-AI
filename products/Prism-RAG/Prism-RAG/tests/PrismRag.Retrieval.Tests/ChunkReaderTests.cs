using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>
/// The direct reads of chunks the agentic tools make (WP-7.1; design document 06, section 14.1): a regular-expression
/// search in reading order, by the store or by a bounded scan, keyword-only and vector-only searches, listings with
/// neighbours, and a search of metadata, each confined to the scope and to the visible generation.
/// </summary>
[Trait("Category", "Component")]
public sealed class ChunkReaderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<T> ReadAsync<T>(RetrievalHarness harness, Func<IChunkReader, Task<T>> read)
    {
        await using var scope = harness.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<IChunkReader>());
    }

    private static ChunkScope Scope(RetrievalHarness harness, params DocumentId[] documents) =>
        new([harness.Dataset]) { Documents = documents.Length == 0 ? null : documents };

    [Theory]
    [InlineData(SearchCapabilities.None)]
    [InlineData(SearchCapabilities.Regex)]
    public async Task Regex_results__come_in_reading_order__at_most_thirty(SearchCapabilities masked)
    {
        using var harness = new RetrievalHarness(masked);
        var second = DocumentId.New();
        var first = new DocumentId(Guid.Parse("00000000-0000-7000-8000-000000000001"));
        var later = new DocumentId(Guid.Parse("ffffffff-ffff-7fff-bfff-ffffffffffff"));
        await harness.SeedAsync([.. Enumerable.Range(0, 40).Select(index => new Seed($"late{index}", $"Invoice INV-{index:000} was paid.", later, Ordinal: index))]);
        await harness.SeedAsync(new Seed("b", "Invoice INV-900 is due.", first, Ordinal: 2), new Seed("a", "The invoice inv-901 is open.", first, Ordinal: 1), new Seed("x", "Nothing here.", second));

        var found = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), @"inv-\d{3}", Cancellation));

        found.Value.Should().HaveCount(IChunkReader.GrepLimit);
        found.Value.Take(2).Select(hit => hit.Chunk.Id).Should().Equal("a", "b");
        found.Value.Skip(2).Select(hit => hit.Ordinal).Should().BeInAscendingOrder();
        found.Value[0].Snippet.Should().Contain("inv-901");
        found.Value[0].Chunk.DocumentName.Should().Be($"{first}.txt");
    }

    [Fact]
    public async Task The_scan_fallback__reads_no_more_than_its_budget()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.Regex, settings: new Dictionary<string, string?> { ["Prism:Rag:Retrieval:Reading:ScanBudget"] = "5" });
        await harness.SeedAsync([.. Enumerable.Range(0, 10).Select(index => new Seed($"c{index}", index == 8 ? "The needle." : "Hay.", Ordinal: index))]);

        var found = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "needle", Cancellation));

        found.Value.Should().BeEmpty("the match lies beyond the budget of five records");
    }

    [Fact]
    public async Task A_pattern_that_is_not_a_regular_expression__fails_with_why()
    {
        using var harness = new RetrievalHarness();

        var found = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "(unclosed", Cancellation));
        var empty = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "", Cancellation));

        found.Error.Code.Should().Be(RetrievalErrors.InvalidPattern);
        found.Error.Message.Should().Contain("not a regular expression");
        empty.Error.Code.Should().Be(RetrievalErrors.InvalidPattern);
    }

    [Fact]
    public async Task Keyword_search__ranks_by_terms_alone__and_semantic_search_by_vectors_alone()
    {
        using var harness = new RetrievalHarness();
        var unrelated = new float[RetrievalHarness.Dimensions];
        unrelated[0] = 1;
        await harness.SeedAsync(
            new Seed("terms", "Annual leave is twenty-five days.", Vector: unrelated, Ordinal: 1),
            new Seed("vector", "Something else entirely.", Ordinal: 2),
            new Seed("other", "Parking is free.", Vector: unrelated, Ordinal: 3));
        var query = "Something else entirely.";

        var keywords = await ReadAsync(harness, reader => reader.SearchKeywordsAsync(Scope(harness), "annual leave", 5, Cancellation));
        var semantic = await ReadAsync(harness, reader => reader.SearchSemanticAsync(Scope(harness), query, 1, Cancellation));

        keywords.Value.Select(hit => hit.Chunk.Id).Should().Equal("terms");
        keywords.Value[0].Snippet.Should().Contain("Annual leave");
        semantic.Value.Select(hit => hit.Chunk.Id).Should().Equal("vector");
    }

    [Fact]
    public async Task A_store_without_a_leg__answers_nothing_for_it__and_says_so_in_its_modes()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.Lexical | SearchCapabilities.Dense);
        await harness.SeedAsync(new Seed("a", "Annual leave."));

        var modes = await ReadAsync(harness, reader => Task.FromResult(reader.Modes));
        var keywords = await ReadAsync(harness, reader => reader.SearchKeywordsAsync(Scope(harness), "leave", 5, Cancellation));
        var semantic = await ReadAsync(harness, reader => reader.SearchSemanticAsync(Scope(harness), "leave", 5, Cancellation));

        modes.Should().Be(ChunkSearchModes.None);
        keywords.Value.Should().BeEmpty();
        semantic.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task A_listing__gives_the_chunks_and_their_neighbours__in_order__each_once__with_the_total()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync([.. Enumerable.Range(0, 10).Select(index => new Seed($"c{index}", $"Part {index}.", Ordinal: index))]);

        var listed = await ReadAsync(harness, reader => reader.ListAsync(Scope(harness), harness.Document, ["c5", "c3", "c4", "missing"], 1, Cancellation));

        listed.Value.Total.Should().Be(10);
        listed.Value.DocumentName.Should().Be($"{harness.Document}.txt");
        listed.Value.Chunks.Select(hit => hit.Chunk.Id).Should().Equal("c2", "c3", "c4", "c5", "c6");
        listed.Value.Chunks[0].Snippet.Should().Be("Part 2.");
    }

    [Fact]
    public async Task Reads__keep_to_the_documents_named__and_refuse_one_outside_the_datasets()
    {
        using var harness = new RetrievalHarness();
        var other = DocumentId.New();
        await harness.SeedAsync(new Seed("mine", "The leave policy.", Ordinal: 1), new Seed("theirs", "The leave rules.", other, Ordinal: 1));

        var narrowed = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness, other), "leave", Cancellation));
        var outside = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness, DocumentId.New()), "leave", Cancellation));
        var hidden = await ReadAsync(harness, reader => reader.GrepAsync(new ChunkScope([DatasetId.New()]), "leave", Cancellation));
        var listing = await ReadAsync(harness, reader => reader.ListAsync(Scope(harness), DocumentId.New(), ["mine"], 1, Cancellation));

        narrowed.Value.Select(hit => hit.Chunk.Id).Should().Equal("theirs");
        outside.Error.Code.Should().Be(RetrievalErrors.DocumentNotFound);
        hidden.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
        listing.Error.Code.Should().Be(RetrievalErrors.DocumentNotFound);
    }

    [Fact]
    public async Task A_generation_being_replaced__is_not_read()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("old", "Leave was twenty days.", Ordinal: 1, Generation: 1), new Seed("new", "Leave is twenty-five days.", Ordinal: 1, Generation: 2));
        harness.Transitions.Set = new TransitionSet(new Dictionary<DocumentId, int> { [harness.Document] = 2 });

        var grep = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "leave", Cancellation));
        var listed = await ReadAsync(harness, reader => reader.ListAsync(Scope(harness), harness.Document, ["new"], 3, Cancellation));
        var keywords = await ReadAsync(harness, reader => reader.SearchKeywordsAsync(Scope(harness), "leave", 5, Cancellation));

        grep.Value.Select(hit => hit.Chunk.Id).Should().Equal("new");
        listed.Value.Chunks.Select(hit => hit.Chunk.Id).Should().Equal("new");
        listed.Value.Total.Should().Be(1);
        keywords.Value.Select(hit => hit.Chunk.Id).Should().Equal("new");
    }

    [Fact]
    public async Task A_metadata_search__names_the_documents_that_match__without_content()
    {
        using var harness = new RetrievalHarness();
        var other = DocumentId.New();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { MetadataFields = [new MetadataFieldDefinition("year", "number"), new MetadataFieldDefinition("team", "string")] };
        await harness.SeedAsync(
            new Seed("a1", "Report one.", Ordinal: 1) { Metadata = new Dictionary<string, object?> { ["year"] = 2025, ["team"] = "sales" } },
            new Seed("a2", "Report one, part two.", Ordinal: 2) { Metadata = new Dictionary<string, object?> { ["year"] = 2025, ["team"] = "sales" } },
            new Seed("b1", "Report two.", other, Ordinal: 1) { Metadata = new Dictionary<string, object?> { ["year"] = 2024, ["team"] = "sales" } });

        var found = await ReadAsync(harness, reader => reader.SearchMetadataAsync(Scope(harness), [new MetadataCondition("year", "=", System.Text.Json.JsonSerializer.SerializeToElement(2025))], "and", Cancellation));
        var either = await ReadAsync(harness, reader => reader.SearchMetadataAsync(Scope(harness), [new MetadataCondition("team", "=", System.Text.Json.JsonSerializer.SerializeToElement("sales"))], "or", Cancellation));
        var unknown = await ReadAsync(harness, reader => reader.SearchMetadataAsync(Scope(harness), [new MetadataCondition("colour", "=", System.Text.Json.JsonSerializer.SerializeToElement("red"))], "and", Cancellation));
        var none = await ReadAsync(harness, reader => reader.SearchMetadataAsync(Scope(harness), [], "and", Cancellation));

        found.Value.Should().ContainSingle().Which.Should().Be(new DocumentMatch(harness.Document, $"{harness.Document}.txt", 2));
        either.Value.Select(match => match.Document).Should().BeEquivalentTo([harness.Document, other]);
        unknown.Error.Message.Should().Contain("colour");
        none.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Every_read__refuses_no_datasets__a_hidden_one__and_datasets_of_different_models()
    {
        using var harness = new RetrievalHarness();
        var other = DatasetId.New();
        harness.Catalog.Datasets[other] = new SearchableDataset(other, harness.Workspace, "Other", "en", "other@main@scripted", RetrievalHarness.Dimensions, 0);
        var hidden = new ChunkScope([DatasetId.New()]);

        var none = await ReadAsync(harness, reader => reader.GrepAsync(new ChunkScope([]), "x", Cancellation));
        var mixed = await ReadAsync(harness, reader => reader.GrepAsync(new ChunkScope([harness.Dataset, other]), "x", Cancellation));
        var keywords = await ReadAsync(harness, reader => reader.SearchKeywordsAsync(hidden, "x", 5, Cancellation));
        var semantic = await ReadAsync(harness, reader => reader.SearchSemanticAsync(hidden, "x", 5, Cancellation));
        var listing = await ReadAsync(harness, reader => reader.ListAsync(hidden, harness.Document, ["a"], 1, Cancellation));
        var metadata = await ReadAsync(harness, reader => reader.SearchMetadataAsync(hidden, [new MetadataCondition("year", "=")], "and", Cancellation));

        none.Error.Code.Should().Be(RetrievalErrors.Invalid);
        mixed.Error.Code.Should().Be(RetrievalErrors.EmbeddingModelsDiffer);
        keywords.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
        semantic.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
        listing.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
        metadata.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
    }

    [Fact]
    public async Task A_query_without_terms__finds_nothing__and_a_long_chunk_is_shown_around_its_match()
    {
        using var harness = new RetrievalHarness();
        var words = string.Join(" ", Enumerable.Range(0, 80).Select(index => $"word{index}"));
        await harness.SeedAsync(new Seed("long", $"{words} the needle is here {words}", Ordinal: 1));

        var keywords = await ReadAsync(harness, reader => reader.SearchKeywordsAsync(Scope(harness), "?!", 5, Cancellation));
        var grep = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "needle", Cancellation));

        keywords.Value.Should().BeEmpty();
        var snippet = grep.Value.Single().Snippet;
        snippet.Should().StartWith("…").And.EndWith("…").And.Contain("the needle is here");
        snippet.Length.Should().BeLessThan(260);
    }

    [Fact]
    public async Task A_pattern_that_runs_too_long_on_a_chunk__does_not_match_it()
    {
        // The slow chunk takes the pattern longer than any limit, its tries doubling with each letter. The limit leaves the
        // quick one time on a busy machine: with a millisecond it ran out of it as well (D-R1-80).
        using var harness = new RetrievalHarness(SearchCapabilities.Regex, settings: new Dictionary<string, string?> { ["Prism:Rag:Retrieval:Reading:RegexTimeoutMs"] = "500" });
        await harness.SeedAsync(new Seed("slow", new string('a', 5000) + "!", Ordinal: 1), new Seed("quick", "b", Ordinal: 2));

        var found = await ReadAsync(harness, reader => reader.GrepAsync(Scope(harness), "^(a|aa)+$|b", Cancellation));

        found.Value.Select(hit => hit.Chunk.Id).Should().Equal("quick");
    }
}
