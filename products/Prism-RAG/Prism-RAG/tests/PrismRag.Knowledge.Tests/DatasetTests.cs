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
            null,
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
        var bad = ParserRules.Check(new ParserSettings(Vision: new VisionSettings(true, "gpt-4o", new string('x', 4001)), SpeechModel: "whisper"), "parser");
        var good = ParserRules.Check(new ParserSettings(Ocr: false, Vision: new VisionSettings(true, "gpt-4o@main@openai", "Describe it."), SpeechModel: "whisper@main@openai"), "parser");

        bad.Select(error => error.Key).Should().BeEquivalentTo(["parser.vision.model", "parser.vision.prompt", "parser.speechModel"]);
        good.Should().BeEmpty();
        ParserRules.Check(new ParserSettings(ParserId: "Vision PDF"), "parser").Select(error => error.Key).Should().Equal("parser.parserId");
        ParserRules.Check(new ParserSettings(ParserId: "document-intelligence.layout"), "parser").Should().BeEmpty();
    }

    [Fact]
    public void Page_ranges__are_checked()
    {
        ParserRules.Check(new ParserSettings("10-2"), "parser").Select(error => error.Key).Should().Equal("parser.pageRanges");
        ParserRules.Check(new ParserSettings("1-10, 15"), "parser").Should().BeEmpty();
        ParserRules.Check(new ParserSettings("0"), "parser").Should().NotBeEmpty();
        ParserRules.Check(new ParserSettings("1-2-3"), "parser").Should().NotBeEmpty();
        ParserRules.Check(new ParserSettings("a-b"), "parser").Should().NotBeEmpty();
    }

    [Fact]
    public void A_datasets_settings__are_checked_field_by_field()
    {
        var refused = Dataset.Create(
            DatasetId.New(new IdFactory(_time)), TenantId.New(new IdFactory(_time)), TestSubjects.New(), "Handbooks", null, null, SharingScope.Private, "embed@main@scripted", 64, null,
            new DatasetSettings([new MetadataFieldDefinition("file_name", "text"), new MetadataFieldDefinition("2nd", "colour")], ["author"]),
            _time.GetUtcNow());
        var good = new DatasetSettings([new MetadataFieldDefinition("department", "text", "Who wrote it", ["Finance"])], ["file_name"]);
        var accepted = Dataset.Create(
            DatasetId.New(new IdFactory(_time)), TenantId.New(new IdFactory(_time)), TestSubjects.New(), "Handbooks", null, null, SharingScope.Private, "embed@main@scripted", 64, null, good, _time.GetUtcNow());

        FieldsOf(refused.Error).Should().BeEquivalentTo(["settings.metadataFields", "settings.builtInMetadata"]);
        accepted.Value.Settings.Should().Be(good);
        accepted.Value.Update(null, null, null, null, null, new DatasetSettings([new MetadataFieldDefinition("a", "text"), new MetadataFieldDefinition("a", "number")]), _time.GetUtcNow())
            .IsFailure.Should().BeTrue("two fields of one name");
        Create().Value.Settings.Should().Be(DatasetSettings.None);
    }

    [Fact]
    public void Defaults__are_those_of_the_method()
    {
        var general = IngestionDefaults.For(IngestionDefaults.DefaultTemplate);

        general.Template.Should().Be("general");
        general.Chunker.ChunkSize.Should().Be(512);
        general.Chunker.OverlapPercent.Should().Be(0);
        general.Chunker.Delimiters.Should().StartWith("\n");
        general.Indexer.FilenameWeight.Should().Be(0.1);
        general.Indexer.EmbeddedFields.Should().Equal("text");
        IngestionDefaults.For("one").Template.Should().Be("one");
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
    public void Changing_the_settings__does_not_touch_the_counts()
    {
        var dataset = Create().Value;
        dataset.RecordStats(new DatasetStats(3, 30, 900, 4096));
        dataset.TakeDomainEvents();

        dataset.Update(null, null, null, null, null, new DatasetSettings(BuiltInMetadata: ["file_name"]), _time.GetUtcNow()).IsSuccess.Should().BeTrue();

        dataset.Stats.Should().Be(new DatasetStats(3, 30, 900, 4096));
        dataset.Settings.BuiltInMetadata.Should().Equal("file_name");
        dataset.DomainEvents.OfType<DatasetChanged>().Single().SettingsChanged.Should().BeTrue();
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
        changes.Should().OnlyContain(change => !change.SettingsChanged);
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
