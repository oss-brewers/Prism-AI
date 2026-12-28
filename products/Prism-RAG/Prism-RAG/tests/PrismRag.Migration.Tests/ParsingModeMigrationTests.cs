using System.Text.Json.Nodes;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Tests;

/// <summary>
/// A dataset's parsing mode becomes template pins (C7.1): the built-in template of its method alone when its settings are
/// that template's, and otherwise a tenant template that extends it with the settings that differ, pinned in its place.
/// A database of the platform's form is refused by the migrator, so the import is where a parsing mode still arrives.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ParsingModeMigrationTests
{
    [Theory]
    [InlineData("naive", "builtin/general@1")]
    [InlineData("manual", "builtin/manual@1")]
    [InlineData("table", "builtin/table@1")]
    [InlineData("one", "builtin/one@1")]
    public void A_dataset_with_its_methods_settings__is_pinned_to_the_built_in_template_alone(string source, string pin)
    {
        var request = DatasetSettingsMapping.Map(TestExports.Dataset(source, "{}"), new MigrationReport(), out _);

        Pins(request).Should().Equal(pin);
        request.ContainsKey("ingestionTemplate").Should().BeFalse();
        request.ContainsKey("template").Should().BeFalse("a dataset has no parsing mode any more");
    }

    [Fact]
    public void A_dataset_with_its_own_settings__is_pinned_to_a_tenant_template_that_extends_its_methods()
    {
        var request = DatasetSettingsMapping.Map(
            TestExports.Dataset("naive", """{"chunk_token_num":300,"delimiter":"\n","overlapped_percent":10,"pages":[[1,5]]}"""),
            new MigrationReport(),
            out _);

        var template = request["ingestionTemplate"]!.AsObject();
        template["kind"]!.GetValue<string>().Should().Be("ingestion");
        template["extends"]!.GetValue<string>().Should().Be("builtin/general@1");
        template["name"]!.GetValue<string>().Should().Be("import-kbtest").And.MatchRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$");
        Pins(request).Should().Equal("import-kbtest");

        var stages = template["stages"]!.AsObject();
        stages.Select(stage => stage.Key).Should().BeEquivalentTo(["parse", "chunk"], "only what differs from the built-in template is written");
        stages["chunk"]!["chunker"]!.GetValue<string>().Should().Be("token");
        stages["chunk"]!["chunkSize"]!.GetValue<int>().Should().Be(300);
        stages["chunk"]!["overlapPercent"]!.GetValue<int>().Should().Be(10);
        stages["parse"]!["parser"]!.GetValue<string>().Should().Be("auto");
        stages["parse"]!["pageRanges"]!.GetValue<string>().Should().Be("1-5");
    }

    [Fact]
    public void Delimiters_of_more_than_one_character__are_written_as_the_template_reads_them()
    {
        var request = DatasetSettingsMapping.Map(TestExports.Dataset("naive", """{"delimiter":"\n`##`!"}"""), new MigrationReport(), out _);

        request["ingestionTemplate"]!["stages"]!["chunk"]!["delimiters"]!.GetValue<string>().Should().Be("\n`##`!");
    }

    [Theory]
    [InlineData("kb-test", "import-kbtest")]
    [InlineData("3F2A-11", "import-3f2a11")]
    [InlineData("---", "import-dataset")]
    public void The_tenant_templates_name__is_a_template_name(string sourceId, string name) =>
        DatasetSettingsMapping.TemplateName(sourceId).Should().Be(name);

    private static IEnumerable<string> Pins(JsonObject request) => request["templates"]!.AsArray().Select(pin => pin!.GetValue<string>());
}
