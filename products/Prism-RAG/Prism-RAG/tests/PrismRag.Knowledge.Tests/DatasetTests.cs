using Microsoft.Extensions.Time.Testing;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Unit")]
public sealed class DatasetTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));

    private static Result<Dataset> Create(string name = "Handbooks", int? priority = null, string? language = null, string? description = null, int dimensions = 64) =>
        Dataset.Create(
            DatasetId.New(new IdFactory(_time)),
            TenantId.New(new IdFactory(_time)),
            TestSubjects.New(),
            name,
            description,
            language,
            SharingScope.Private,
            "embed@main@scripted",
            dimensions,
            priority,
            ParsingModeDefaults.For("general"),
            _time.GetUtcNow());

    private static IReadOnlyCollection<string> FieldsOf(Error error) => ((ValidationError)error).Errors.Keys.ToList();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_name__is_required(string name) => FieldsOf(Create(name).Error).Should().Equal("name");

    [Fact]
    public void A_name__has_at_most_128_characters__and_is_trimmed()
    {
        Create(new string('a', 129)).Error.Code.Should().Be(KnowledgeErrors.DatasetInvalid);
        var dataset = Create("  " + new string('a', 128) + "  ").Value;

        dataset.Name.Should().HaveLength(128);
        dataset.NameKey.Should().Be(new string('A', 128), "names are unique whatever their case");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void The_priority__is_0_to_100(int priority) => FieldsOf(Create(priority: priority).Error).Should().Equal("priority");

    [Fact]
    public void Language_description_and_dimensions__are_checked()
    {
        FieldsOf(Create(language: "en_GB!", description: new string('d', 2001), dimensions: 0).Error).Should().BeEquivalentTo(["language", "description", "embeddingModel"]);
        FieldsOf(Create(language: new string('a', 36)).Error).Should().Equal("language");
        FieldsOf(Create(language: "  ").Error).Should().Equal("language");
        FieldsOf(Create(name: null!).Error).Should().Equal("name");
        var dataset = Create(language: "pt-BR", priority: 100).Value;

        dataset.Language.Should().Be("pt-BR");
        dataset.Priority.Should().Be(100);
        Create().Value.Language.Should().Be(Dataset.DefaultLanguage);
    }

    [Fact]
    public void The_vision_and_speech_models__must_be_references_and_the_prompt_short()
    {
        var bad = ParsingModeDefaults.Resolve(null, new ParserSettings(Vision: new VisionSettings(true, "gpt-4o", new string('x', 4001)), SpeechModel: "whisper"), null, null);
        var good = ParsingModeDefaults.Resolve(null, new ParserSettings(Ocr: false, Vision: new VisionSettings(true, "gpt-4o@main@openai", "Describe it."), SpeechModel: "whisper@main@openai"), null, null);

        bad.Error.Should().BeOfType<ValidationError>().Which.Errors.Select(error => error.Key).Should().BeEquivalentTo(["parser.vision.model", "parser.vision.prompt", "parser.speechModel"]);
        good.IsSuccess.Should().BeTrue();
        good.Value.Parser.Ocr.Should().BeFalse();
        ParsingModeDefaults.Resolve(null, new ParserSettings(ParserId: "Vision PDF"), null, null).Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().Equal("parser.parserId");
        ParsingModeDefaults.Resolve(null, new ParserSettings(ParserId: "document-intelligence.layout"), null, null).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Child_delimiters_and_column_roles__are_checked__and_the_catalogue_describes_every_template()
    {
        var bad = ParsingModeDefaults.Resolve("table", null, new ChunkerSettings(512, 0, ["\n"], ChildDelimiters: new string('.', 101), ColumnRoles: new Dictionary<string, string> { ["Price"] = "filter" }), null);
        var good = ParsingModeDefaults.Resolve("table", null, new ChunkerSettings(512, 0, ["\n"], ChildDelimiters: "。", ColumnRoles: new Dictionary<string, string> { ["Price"] = "metadata" }), null);

        bad.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().BeEquivalentTo(["chunker.childDelimiters", "chunker.columnRoles"]);
        good.Value.Chunker.ColumnRoles!["Price"].Should().Be("metadata");
        ParsingModeDefaults.Resolve(null, null, new ChunkerSettings(512, 0, ["\n"], ChildDelimiters: string.Empty), null).IsFailure.Should().BeTrue();
        ParsingModeDefaults.Catalog.Select(template => template.Id).Should().Equal(ParsingModeDefaults.Templates);
    }

    [Fact]
    public void The_enrichment_settings__are_checked_field_by_field__and_kept_when_a_template_is_kept()
    {
        var bad = ParsingModeDefaults.Resolve(null, null, null, null, enrichment: new EnrichmentSettings(
            Keywords: 31,
            Questions: -1,
            MetadataFields: [new MetadataFieldDefinition("file_name", "text"), new MetadataFieldDefinition("2nd", "colour")],
            BuiltInMetadata: ["author"],
            Prompts: new Dictionary<string, string> { ["sentiment"] = "Judge it." },
            Model: "gpt-4o"));
        var good = new EnrichmentSettings(Keywords: 5, Questions: 2, Summary: true, MetadataFields: [new MetadataFieldDefinition("department", "text", "Who wrote it", ["Finance"])], BuiltInMetadata: ["file_name"], Prompts: new Dictionary<string, string> { ["keywords"] = "Keywords: {{ chunks }}" }, Model: "gpt-4o@main@openai", Required: true);
        var accepted = ParsingModeDefaults.Resolve(null, null, null, null, enrichment: good);
        var kept = ParsingModeDefaults.Resolve(null, null, new ChunkerSettings(256, 0, ["\n"]), null, accepted.Value);

        bad.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().BeEquivalentTo(["enrichment.keywords", "enrichment.questions", "enrichment.metadataFields", "enrichment.builtInMetadata", "enrichment.prompts", "enrichment.model"]);
        accepted.Value.Enrichment.Should().Be(good);
        kept.Value.Enrichment.Should().Be(good, "changing the chunker keeps the enrichment");
        ParsingModeDefaults.Resolve(null, null, null, null, enrichment: new EnrichmentSettings(MetadataFields: [new MetadataFieldDefinition("a", "text"), new MetadataFieldDefinition("a", "number")])).IsFailure.Should().BeTrue("two fields of one name");
    }

    [Fact]
    public void Defaults__are_applied_per_template()
    {
        var general = ParsingModeDefaults.Resolve(null, null, null, null).Value;
        var one = ParsingModeDefaults.Resolve("one", null, new ChunkerSettings(1024, 10, ["\n"]), null).Value;

        general.Template.Should().Be("general");
        general.Chunker.ChunkSize.Should().Be(512);
        general.Chunker.OverlapPercent.Should().Be(0);
        general.Chunker.Delimiters.Should().StartWith("\n");
        general.Indexer.FilenameWeight.Should().Be(0.1);
        general.Indexer.EmbeddedFields.Should().Equal("text");
        one.Template.Should().Be("one");
        one.Chunker.ChunkSize.Should().Be(1024);
        one.Indexer.Should().BeEquivalentTo(general.Indexer, "a setting not given takes the template's default");
    }

    [Fact]
    public void Settings_out_of_range_and_unknown_templates__are_refused_field_by_field()
    {
        ParsingModeDefaults.Resolve("novel", null, null, null).Error.Code.Should().Be(KnowledgeErrors.TemplateUnknown);
        var refused = ParsingModeDefaults.Resolve(
            "general",
            new ParserSettings("10-2"),
            new ChunkerSettings(32, 60, []),
            new IndexerSettings(1.5, ["text", "pictures"]));

        FieldsOf(refused.Error).Should().BeEquivalentTo(["parser.pageRanges", "chunker.chunkSize", "chunker.overlapPercent", "chunker.delimiters", "indexer.filenameWeight", "indexer.embeddedFields"]);
        ParsingModeDefaults.Resolve("general", new ParserSettings("1-10, 15"), null, null).IsSuccess.Should().BeTrue();
        ParsingModeDefaults.Resolve("general", new ParserSettings("0"), null, null).IsFailure.Should().BeTrue();
        ParsingModeDefaults.Resolve("general", new ParserSettings("1-2-3"), null, null).IsFailure.Should().BeTrue();
        ParsingModeDefaults.Resolve("general", new ParserSettings("a-b"), null, null).IsFailure.Should().BeTrue();
        FieldsOf(ParsingModeDefaults.Resolve("general", null, null, new IndexerSettings(0.1, null!)).Error).Should().Equal("indexer.embeddedFields");
        FieldsOf(ParsingModeDefaults.Resolve("general", null, new ChunkerSettings(512, 0, null!), new IndexerSettings(0.1, [])).Error).Should().BeEquivalentTo(["chunker.delimiters", "indexer.embeddedFields"]);
    }

    [Fact]
    public void Keeping_the_template__keeps_its_settings__and_a_new_template_starts_from_its_defaults()
    {
        var current = ParsingModeDefaults.Resolve("general", null, new ChunkerSettings(256, 20, ["\n"]), null).Value;

        ParsingModeDefaults.Resolve(null, null, null, new IndexerSettings(0.2, ["text"]), current).Value.Chunker.ChunkSize.Should().Be(256);
        ParsingModeDefaults.Resolve("one", null, null, null, current).Value.Chunker.ChunkSize.Should().Be(512);
    }

    [Fact]
    public void The_embedding_model__changes_freely_without_chunks__and_with_them_only_to_a_checked_compatible_model()
    {
        var dataset = Create().Value;

        dataset.ChangeEmbeddingModel("embed@main@scripted", 64, null, _time.GetUtcNow()).IsSuccess.Should().BeTrue("the same model is no change");
        dataset.ChangeEmbeddingModel("other@main@scripted", 0, null, _time.GetUtcNow()).IsFailure.Should().BeTrue("a model without dimensions is refused");
        dataset.ChangeEmbeddingModel("other@main@scripted", 128, null, _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        dataset.EmbeddingDimensions.Should().Be(128);
        dataset.RecordStats(new DatasetStats(1, 5, 40, 1024));

        dataset.ChangeEmbeddingModel("third@main@scripted", 128, null, _time.GetUtcNow()).Error.Code.Should().Be(KnowledgeErrors.EmbeddingModelLocked);
        dataset.ChangeEmbeddingModel("third@main@scripted", 128, new EmbeddingCompatibility(false, "third@main@scripted", 5, 128, 128, 0.85, "is not compatible."), _time.GetUtcNow()).Error.Message.Should().Contain("is not compatible");
        dataset.ChangeEmbeddingModel("third@main@scripted", 128, new EmbeddingCompatibility(true, "fourth@main@scripted", 5, 128, 128, 0.95, "is compatible."), _time.GetUtcNow()).IsFailure.Should().BeTrue("the check was of another model");
        dataset.EmbeddingModel.Should().Be("other@main@scripted");
        dataset.ChangeEmbeddingModel("third@main@scripted", 128, new EmbeddingCompatibility(true, "third@main@scripted", 5, 128, 128, 0.95, "is compatible."), _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        dataset.EmbeddingModel.Should().Be("third@main@scripted");
    }

    [Fact]
    public void Changing_the_parsing_mode__does_not_touch_the_counts()
    {
        var dataset = Create().Value;
        dataset.RecordStats(new DatasetStats(3, 30, 900, 4096));
        dataset.TakeDomainEvents();

        dataset.Update(null, null, null, null, null, ParsingModeDefaults.For("one"), _time.GetUtcNow()).IsSuccess.Should().BeTrue();

        dataset.Stats.Should().Be(new DatasetStats(3, 30, 900, 4096));
        dataset.ParsingMode.Template.Should().Be("one");
        dataset.DomainEvents.OfType<DatasetChanged>().Single().ParsingChanged.Should().BeTrue();
    }

    [Fact]
    public void Changing_the_sharing_scope__raises_an_event_that_says_so()
    {
        var dataset = Create().Value;
        dataset.DomainEvents.Should().ContainSingle(domainEvent => domainEvent is DatasetOpened);
        dataset.TakeDomainEvents();

        dataset.Update("Shared handbooks", "For everyone", "en", SharingScope.Workspace, 5, null, _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        dataset.Update(null, null, null, SharingScope.Workspace, null, null, _time.GetUtcNow()).IsSuccess.Should().BeTrue();

        var changes = dataset.DomainEvents.OfType<DatasetChanged>().ToList();
        changes.Select(change => change.SharingChanged).Should().Equal(true, false);
        changes.Should().OnlyContain(change => !change.ParsingChanged);
        dataset.SharingScope.Should().Be(SharingScope.Workspace);
        dataset.Name.Should().Be("Shared handbooks");
        dataset.Update(new string('n', 129), null, null, null, null, null, _time.GetUtcNow()).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Deleting__is_recorded_once()
    {
        var dataset = Create().Value;
        dataset.TakeDomainEvents();

        dataset.Delete(_time.GetUtcNow());
        dataset.Delete(_time.GetUtcNow());

        dataset.DeletedAt.Should().NotBeNull();
        dataset.DomainEvents.Should().ContainSingle(domainEvent => domainEvent is DatasetRemoved);
    }
}
