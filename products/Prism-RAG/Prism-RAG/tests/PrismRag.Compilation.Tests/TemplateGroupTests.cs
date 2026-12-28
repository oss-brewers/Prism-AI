using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Unit")]
public sealed class TemplateGroupTests
{
    private static readonly CompilerRegistry _registry = new([new StubDocumentCompiler(), new StubDatasetCompiler()]);

    private static readonly DateTimeOffset _now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static Result<TemplateGroup> Create(params TemplateRequest[] templates) =>
        TemplateGroup.Create(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), new TemplateGroupRequest("Contracts") { Templates = templates }, _registry.Schemas, _now);

    private static IEnumerable<string> Fields(Result<TemplateGroup> result) =>
        ((ValidationError)result.Error).Errors.Keys;

    [Fact]
    public void Settings__are_validated_against_the_schema_of_their_kind()
    {
        var valid = Create(new TemplateRequest(ArtifactKinds.PageIndex) { Settings = JsonSerializer.SerializeToElement(new { depth = 3 }) });
        var outOfRange = Create(new TemplateRequest(ArtifactKinds.PageIndex) { Settings = JsonSerializer.SerializeToElement(new { depth = 9 }) });
        var unknownSetting = Create(new TemplateRequest(ArtifactKinds.PageIndex) { Settings = JsonSerializer.SerializeToElement(new { colour = "red" }) });

        valid.IsSuccess.Should().BeTrue();
        valid.Value.Of(ArtifactKinds.PageIndex)!.Settings.Should().Be("""{"depth":3}""");
        outOfRange.IsFailure.Should().BeTrue();
        Fields(outOfRange).Should().Equal("templates[0].settings");
        Fields(unknownSetting).Should().Equal("templates[0].settings");
    }

    [Fact]
    public void A_duplicate_kind_in_a_group__is_rejected()
    {
        var result = Create(new TemplateRequest(ArtifactKinds.Wiki), new TemplateRequest(ArtifactKinds.PageIndex), new TemplateRequest(ArtifactKinds.Wiki));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(CompilationErrors.Invalid);
        Fields(result).Should().Equal("templates[2].kind");
    }

    [Fact]
    public void A_kind_no_compiler_makes__a_blank_name_and_long_rules__are_rejected()
    {
        var unknown = Create(new TemplateRequest(ArtifactKinds.Timeline));
        var blank = TemplateGroup.Create(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), new TemplateGroupRequest("  ") { SharingScope = "everyone" }, _registry.Schemas, _now);
        var rules = Create(new TemplateRequest(ArtifactKinds.Wiki) { GlobalRules = new string('x', TemplateGroup.MaximumRulesLength + 1) });

        ((ValidationError)unknown.Error).Errors.Values.Single().Single().Should().Contain("page_index, wiki");
        Fields(blank).Should().BeEquivalentTo("name", "sharingScope");
        Fields(rules).Should().Equal("templates[0].globalRules");
    }

    [Fact]
    public void Replace__swaps_every_template_and_keeps_the_identity()
    {
        var group = Create(new TemplateRequest(ArtifactKinds.Wiki) { GlobalRules = "  Cite the clause.  " }).Value;

        var replaced = group.Replace(new TemplateGroupRequest("Renamed") { SharingScope = "workspace", Templates = [new TemplateRequest(ArtifactKinds.PageIndex)] }, _registry.Schemas, _now.AddMinutes(1));

        replaced.IsSuccess.Should().BeTrue();
        var dto = group.ToDto();
        dto.Name.Should().Be("Renamed");
        dto.SharingScope.Should().Be("workspace");
        dto.Templates.Select(template => template.Kind).Should().Equal(ArtifactKinds.PageIndex);
        dto.UpdatedAt.Should().Be(_now.AddMinutes(1));
        group.Of(ArtifactKinds.Wiki).Should().BeNull();
    }

    [Fact]
    public void A_compiler_is_given__the_template_settings_with_the_global_rules()
    {
        var group = Create(
            new TemplateRequest(ArtifactKinds.PageIndex) { GlobalRules = "Use British English.", Settings = JsonSerializer.SerializeToElement(new { depth = 2 }) },
            new TemplateRequest(ArtifactKinds.Wiki)).Value;

        var settings = CompileContext.SettingsOf(group.Of(ArtifactKinds.PageIndex)!)!.Value;

        settings.GetProperty("depth").GetInt32().Should().Be(2);
        settings.GetProperty("globalRules").GetString().Should().Be("Use British English.");
        CompileContext.SettingsOf(group.Of(ArtifactKinds.Wiki)!).Should().BeNull();
    }

    [Fact]
    public void The_builtins__list_each_kind_once_in_the_design_order_with_its_scope()
    {
        var registry = new CompilerRegistry([new StubDatasetCompiler(), new StubDocumentCompiler(), new StubDocumentCompiler()]);

        var builtins = registry.Builtins();

        builtins.Select(builtin => (builtin.Kind, builtin.Scope)).Should().Equal((ArtifactKinds.PageIndex, "document"), (ArtifactKinds.Wiki, "dataset"));
        registry.Find(ArtifactKinds.Graph).Should().BeNull();
    }

    [Fact]
    public void Records__are_made_from_the_artifacts_that_name_one()
    {
        var document = DocumentId.New();
        CompiledArtifact[] written =
        [
            new() { Key = "a", Title = "A", Body = "Body of A", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "summary", ["summary"] = "Short A" } },
            new() { Key = "b", Title = "B", Body = "Body of B", Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "claim" } },
            new() { Key = "c", Title = "C", Body = "Not indexed" },
            new() { Key = "d", Title = "D", Body = "Unknown record", Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "poem" } },
        ];

        var records = DocumentCompilation.RecordsOf(document, ArtifactKinds.Tree, written).ToList();

        records.Select(record => (record.Kind, record.Text)).Should().Equal((ChunkKind.Summary, "Short A"), (ChunkKind.Claim, "Body of B"));
        records.Select(record => record.Id).Should().OnlyHaveUniqueItems();
        records[0].Fields["artifact_key"].Should().Be("a");
        records.Should().OnlyContain(record => record.Ordinal >= 1_000_000, "records come after the document's own chunks");
    }

    [Fact]
    public void A_long_description__and_a_template_without_a_kind__are_rejected()
    {
        var request = new TemplateGroupRequest("Contracts") { Description = new string('d', TemplateGroup.MaximumDescriptionLength + 1), Templates = [null!, new TemplateRequest(" ")] };

        var result = TemplateGroup.Create(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), request, _registry.Schemas, _now);

        Fields(result).Should().BeEquivalentTo("description", "templates[0].kind", "templates[1].kind");
    }
}
