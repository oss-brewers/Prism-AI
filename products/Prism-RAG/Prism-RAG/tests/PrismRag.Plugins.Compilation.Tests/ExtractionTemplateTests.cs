using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Compilation.Tests;

/// <summary>An extraction that answers from a script and records what it was asked.</summary>
internal sealed class ScriptedExtraction(Func<IReadOnlyList<Chunk>, object?> answer) : ICompilerExtraction
{
    public List<(string Template, IReadOnlyDictionary<string, string> Placeholders, int Chunks, string? Ontology)> Calls { get; } = [];

    public Task<IReadOnlyList<CompilerExtractionItem>?> ExtractAsync(string template, IReadOnlyList<Chunk> chunks, IReadOnlyDictionary<string, string> placeholders, string? ontology, CancellationToken cancellationToken)
    {
        Calls.Add((template, placeholders, chunks.Count, ontology));
        IReadOnlyList<CompilerExtractionItem>? items = answer(chunks) switch
        {
            null => null,
            IEnumerable<CompilerExtractionItem> listed => [.. listed],
            var value => [new CompilerExtractionItem(JsonSerializer.SerializeToElement(value), [.. chunks.Select(chunk => chunk.Id)])],
        };
        return Task.FromResult(items);
    }
}

/// <summary>
/// The compilers on extraction templates (C4.8): where the host gives extraction and the dataset has no prompt of its own,
/// the graph compiler's map step, the timeline and the tree's claims run their built-in templates, and what they write is
/// what the compiler's own prompt gives for the same answers.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ExtractionTemplateTests
{
    private static readonly DocumentId _document = DocumentId.New();

    private static Chunk Of(int ordinal, string text) => new()
    {
        Id = Chunk.ComputeId(_document, ChunkKind.Text, ordinal, text),
        Kind = ChunkKind.Text,
        Ordinal = ordinal,
        Text = text,
        TokenCount = 5,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = _document.ToString() },
    };

    private static IReadOnlyList<Chunk> Graph() =>
    [
        Of(0, "E|Ada Lovelace|person|A mathematician.; E|Analytical Engine|product|A machine.; R|Ada Lovelace|wrote_about|Analytical Engine"),
        Of(1, "E|ada lovelace|Person|She wrote notes.; E|London|place; R|Ada Lovelace|lived_in|London"),
    ];

    // builtin/entities-and-relations' answer for the same passages: source and target, and the chunk of each.
    private static object Entities(IReadOnlyList<Chunk> chunks)
    {
        var entities = new List<object>();
        var relations = new List<object>();
        foreach (var chunk in chunks)
        {
            foreach (var fields in chunk.Text.Split(';', StringSplitOptions.TrimEntries).Select(part => part.Split('|')))
            {
                if (fields is ["E", var name, var type, ..])
                {
                    entities.Add(new { name, type, description = fields.Length > 3 ? fields[3] : string.Empty, chunk = chunk.Id });
                }
                else if (fields is ["R", var source, var relation, var target])
                {
                    relations.Add(new { source, target, type = relation, description = string.Empty, chunk = chunk.Id });
                }
            }
        }

        return new { entities, relations };
    }

    private static async Task<KitCompilationContext> CompileGraphAsync(ICompilerExtraction? extraction, object? settings = null)
    {
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, settings is null ? null : JsonSerializer.SerializeToElement(settings), new RuleChatClient(), Graph(), new CompilationPlan([_document], []))
        {
            Extractions = extraction,
        };
        await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return context;
    }

    private static IEnumerable<string> Fingerprint(IEnumerable<CompiledArtifact> artifacts) =>
        artifacts.Select(artifact => $"{artifact.Key}|{artifact.Title}|{artifact.Body}|{string.Join(',', artifact.SourceChunkIds)}").Order(StringComparer.Ordinal);

    [Fact]
    public async Task The_graph_from_the_entities_template__equals_the_graph_from_the_prompt()
    {
        var extraction = new ScriptedExtraction(Entities);

        var prompted = await CompileGraphAsync(null);
        var templated = await CompileGraphAsync(extraction);

        Fingerprint(templated.Written).Should().Equal(Fingerprint(prompted.Written));
        templated.Edges.Select(edge => (edge.From, edge.Relation, edge.To)).Should().BeEquivalentTo(prompted.Edges.Select(edge => (edge.From, edge.Relation, edge.To)));
        extraction.Calls.Should().ContainSingle().Which.Template.Should().Be(GraphCompiler.EntitiesTemplate);
        extraction.Calls[0].Placeholders.Should().ContainKeys("entities", "relations");
    }

    [Fact]
    public async Task A_prompt_of_the_dataset_s_own__wins_over_the_template()
    {
        var extraction = new ScriptedExtraction(Entities);

        await CompileGraphAsync(extraction, new { prompt = "Extract the entities and the relations of these passages.\n{{ passages }}" });

        extraction.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_extraction__is_a_warning__not_a_failure()
    {
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, null, new RuleChatClient(), Graph(), new CompilationPlan([_document], []))
        {
            Extractions = new ScriptedExtraction(_ => null),
        };

        var outcome = await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        outcome.Warnings.Should().ContainSingle().Which.Code.Should().Be(CompilerCalls.MalformedWarning);
        context.Written.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_timeline_template__with_its_dates_normalised__gives_the_prompt_s_events()
    {
        var texts = new[] { "12 March 2021 | The plant opened.", "2019 | The site was bought.", "June 2020 | Permits were granted." };
        var chunks = texts.Select((text, index) => Compiling.Chunk(index, text)).ToList();

        // builtin/timeline-events' answer, after its map has run dates.normalise@1 on each date.
        var extraction = new ScriptedExtraction(part => new
        {
            events = part.Select(chunk => chunk.Text.Split(" | ", 2)).Zip(part).Select(pair =>
            {
                var date = DateNormalizer.Normalise(pair.First[0])!;
                return new
                {
                    date = new { from = date.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), to = date.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), granularity = JsonNamingPolicy.CamelCase.ConvertName(date.Granularity.ToString()) },
                    title = pair.First[1],
                    chunk = pair.Second.Id,
                };
            }).ToList(),
        });
        var prompted = Compiling.Context(chunks, new RuleChatClient());
        var templated = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), Compiling.Document, null, new RuleChatClient(), chunks, null) { Extractions = extraction };

        await new TimelineCompiler().CompileAsync(prompted, TestContext.Current.CancellationToken);
        await new TimelineCompiler().CompileAsync(templated, TestContext.Current.CancellationToken);

        Fingerprint(templated.Written).Should().Equal(Fingerprint(prompted.Written));
        templated.Written.Select(item => item.Fields["date"]).Should().Equal("2019", "2020-06", "2021-03-12");
        extraction.Calls.Should().ContainSingle().Which.Template.Should().Be(TimelineCompiler.EventsTemplate);
    }

    [Fact]
    public async Task The_claims_template__writes_supported_claims__and_drops_one_whose_quote_is_not_in_its_chunk()
    {
        var chunks = Compiling.Energy();
        var extraction = new ScriptedExtraction(part =>
        {
            var words = part[0].Text.Split(' ');
            return part.Select(chunk => new CompilerExtractionItem(
                    JsonSerializer.SerializeToElement(new { statement = "It says " + string.Join(' ', chunk.Text.Split(' ').Take(5)), quote = string.Join(' ', chunk.Text.Split(' ').Take(3)), chunk = chunk.Id }),
                    [chunk.Id]))
                .Append(new CompilerExtractionItem(JsonSerializer.SerializeToElement(new { statement = "The moon is cheese.", quote = "made of cheese" }), [part[0].Id]))
                .Append(new CompilerExtractionItem(JsonSerializer.SerializeToElement(new { statement = "Quoted from another chunk.", quote = string.Join(' ', words.Take(3)) }), [part[^1].Id]))
                .ToList();
        });
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), Compiling.Document, JsonSerializer.SerializeToElement(new { threshold = 0.3, ratio = 0.5, claims = true }), new RuleChatClient(), chunks, null)
        {
            Embeddings = new HashEmbeddingGenerator(),
            Extractions = extraction,
        };

        var outcome = await new TreeCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        var claims = context.Written.Where(artifact => Compiling.Field(artifact, CompiledRecords.Field) == "claim").ToList();
        claims.Should().HaveCount(chunks.Count, "one claim per chunk is supported by its quote");
        claims.Should().OnlyContain(claim => claim.SourceChunkIds.Count == 1 && claim.Fields["chunk_id"] == claim.SourceChunkIds[0]);
        outcome.Warnings!.Where(warning => warning.Code == TreeCompiler.UnsupportedClaimWarning).Should().HaveCount(2 * extraction.Calls.Count, "each group has a claim with no quote in the text and one whose quote is in another chunk than its source");
        extraction.Calls.Should().OnlyContain(call => call.Template == TreeCompiler.ClaimsTemplate);
    }
}

/// <summary>The graph compiler under an ontology (C4.10, <c>GraphOntologyTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class GraphOntologyTests
{
    private static readonly DocumentId _document = DocumentId.New();

    private static IReadOnlyList<Chunk> Chunks() =>
    [
        new()
        {
            Id = Chunk.ComputeId(_document, ChunkKind.Text, 0, "Acme Ltd supplies the master agreement."),
            Kind = ChunkKind.Text,
            Ordinal = 0,
            Text = "Acme Ltd supplies the master agreement.",
            TokenCount = 6,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = _document.ToString() },
        },
    ];

    // What the extraction gives once its ontology classified it: the ontology's types, which no default type list holds.
    private static object Classified(IReadOnlyList<Chunk> chunks) => new
    {
        entities = new object[]
        {
            new { name = "Acme Ltd", type = "Supplier", description = "A supplier.", chunk = chunks[0].Id },
            new { name = "Master agreement", type = "Contract", description = "The agreement.", chunk = chunks[0].Id },
        },
        relations = new object[] { new { source = "Acme Ltd", target = "Master agreement", type = "PARTY_TO", chunk = chunks[0].Id } },
    };

    private static async Task<(KitCompilationContext Context, CompilationOutcome Outcome)> CompileAsync(ICompilerExtraction? extraction)
    {
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, JsonSerializer.SerializeToElement(new { ontology = "supplier-contracts@1" }), new RuleChatClient(), Chunks(), new CompilationPlan([_document], []))
        {
            Extractions = extraction,
        };
        var outcome = await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return (context, outcome);
    }

    [Fact]
    public async Task The_ontology_goes_to_the_extraction__and_the_graph_holds_its_types_and_relations()
    {
        var extraction = new ScriptedExtraction(Classified);

        var (context, _) = await CompileAsync(extraction);

        extraction.Calls.Should().ContainSingle().Which.Ontology.Should().Be("supplier-contracts@1");
        context.Written.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal)).Select(entity => (entity.Title, entity.Fields["type"]))
            .Should().BeEquivalentTo([("Acme Ltd", "Supplier"), ("Master agreement", "Contract")]);
        context.Edges.Should().ContainSingle().Which.Relation.Should().Be("PARTY_TO");
    }

    [Fact]
    public async Task Without_the_extraction_service__the_ontology_cannot_apply__and_says_so()
    {
        var (_, outcome) = await CompileAsync(null);

        outcome.Warnings.Should().Contain(warning => warning.Code == GraphCompiler.OntologyUnavailableWarning);
    }
}

/// <summary>An entity keeps each document's part apart (C5.4, <c>GraphMergeTests</c>; L07, section 3.2).</summary>
[Trait("Category", "Unit")]
public sealed class GraphMergeTests
{
    private static readonly DocumentId _first = DocumentId.New();

    private static readonly DocumentId _second = DocumentId.New();

    private static Chunk Of(DocumentId document, int ordinal, string text) => new()
    {
        Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text),
        Kind = ChunkKind.Text,
        Ordinal = ordinal,
        Text = text,
        TokenCount = 5,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
    };

    private static async Task<KitCompilationContext> CompileAsync(IReadOnlyList<Chunk> chunks, CompilationPlan plan, IReadOnlyList<CompiledArtifact>? stored = null)
    {
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, null, new RuleChatClient(), chunks, plan) { Stored = stored ?? [] };
        await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return context;
    }

    [Fact]
    public async Task An_entity_two_documents_name__holds_each_one_s_description_and_sources_apart__and_a_removed_one_is_subtracted()
    {
        var first = Of(_first, 0, "E|Analytical Engine|product|A machine designed by Babbage.");
        var second = Of(_second, 0, "E|Analytical Engine|product|Described in Lovelace's notes.");
        var both = await CompileAsync([first, second], new CompilationPlan([_first, _second], []));
        var engine = both.Written.Single(artifact => artifact.Title == "Analytical Engine");

        engine.Fields[CompiledRecords.SourceDocuments].Split(',').Should().BeEquivalentTo([_first.ToString(), _second.ToString()]);
        var descriptions = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(engine.Fields[CompiledRecords.Descriptions])!;
        (descriptions[_first.ToString()], descriptions[_second.ToString()]).Should().Be(("A machine designed by Babbage.", "Described in Lovelace's notes."));
        var sources = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(engine.Fields[CompiledRecords.SourcesByDocument])!;
        sources[_first.ToString()].Should().Equal(first.Id);

        // The second document removed: its contribution and its part of the entity go.
        var removed = await CompileAsync([first], new CompilationPlan([], [_second]), both.Written);
        var left = removed.Written.Single(artifact => artifact.Title == "Analytical Engine");
        left.Fields[CompiledRecords.SourceDocuments].Should().Be(_first.ToString());
        left.SourceChunkIds.Should().Equal(first.Id);
    }
}
