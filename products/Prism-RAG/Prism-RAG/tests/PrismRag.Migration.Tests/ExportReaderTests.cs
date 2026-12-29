using System.Text.Json;
using PrismRag.Migration.Export;

namespace PrismRag.Migration.Tests;

/// <summary>The reader of an export (MAPPING.md, sections 2 and 3), on the fixture export and on broken ones.</summary>
[Trait("Category", "Unit")]
public sealed class ExportReaderTests
{
    [Fact]
    public void Fixture_export_parsed()
    {
        var export = TestExports.Read();

        export.Manifest.MappingVersion.Should().Be(ExportReader.MappingVersion);
        export.Manifest.SourceSchema.Should().Be("synthetic fixture");
        export.Users.Select(user => user.Id).Should().Equal("u-alice", "u-bob", "u-carol");
        export.Users.Single(user => user.Id == "u-carol").Active.Should().BeFalse();
        export.Users.Single(user => user.Id == "u-carol").Language.Should().Be("German");
        export.Tenants.Select(tenant => tenant.Name).Should().Equal("Alice's team", "Bob's space");
        export.Memberships.Should().HaveCount(4);
        var owner = export.Memberships.Single(membership => membership.Id == "ut-1");
        owner.Role.Should().Be("owner");
        owner.Defaults.Chat.Should().Be("scripted-chat@FixtureAI");
        owner.Defaults.Embedding.Should().Be("scripted-embed@FixtureAI");
        owner.Defaults.Rerank.Should().BeNull("an empty value is no default");
        owner.Defaults.ByCapability().Select(item => item.Capability).Should().Equal("chat", "embedding");

        export.Models.Select(model => (model.Factory, model.Name, model.ModelType)).Should().Equal(
            ("FixtureAI", "scripted-chat", "chat"),
            ("FixtureAI", "scripted-embed", "embedding"),
            ("UnknownVendor", "mystery-model", "chat"));
        export.Models.Single(model => model.Factory == "UnknownVendor").BaseUrl.Should().Be("http://models.example.test/v1");

        export.Datasets.Select(dataset => dataset.Id).Should().Equal("kb-manuals", "kb-faq", "kb-bob");
        var manuals = export.Datasets[0];
        manuals.Template.Should().Be("naive");
        manuals.Priority.Should().Be(10);
        manuals.SimilarityThreshold.Should().Be(0.2);
        manuals.Settings["chunk_token_num"]!.GetValue<int>().Should().Be(256);
        manuals.Settings["delimiter"]!.GetValue<string>().Should().Be("\n。`##`", "the JSON's escaped line break survives the table's own escaping");
        export.Datasets.Single(dataset => dataset.Id == "kb-bob").Description.Should().Be("Rules,\twith a tab");
        export.Datasets.Single(dataset => dataset.Id == "kb-faq").Description.Should().BeNull("NULL is a value that is not there");

        export.Documents.Select(document => document.Id).Should().Equal("doc-warranty", "doc-returns", "doc-faq", "doc-bob");
        export.Documents[0].Path.Should().Be("objects/folder-1/warranty.txt", "a file of the file manager is stored under its folder");
        export.Documents[1].Path.Should().Be("objects/kb-manuals/returns.md", "any other document under its dataset");
        export.Documents.Should().AllSatisfy(document => File.Exists(export.PathOf(document)).Should().BeTrue(document.Path));

        var assistant = export.Assistants.Should().ContainSingle().Which;
        assistant.ChatModel.Should().Be("scripted-chat@FixtureAI");
        assistant.DatasetIds.Should().Equal("kb-manuals", "kb-gone");
        assistant.TopN.Should().Be(6);
        assistant.PromptSettings["system"]!.GetValue<string>().Should().Contain("{knowledge}\nAnswer");
        assistant.MetadataFilter.Should().BeFalse();

        export.Agents.Select(agent => (agent.Id, agent.Category)).Should().Equal(("cv-qa", "agent_canvas"), ("cv-router", "agent_canvas"), ("cv-pipeline", "dataflow_canvas"));
        export.Agents[0].Tags.Should().Equal("support", "manuals");
        export.Agents[1].TenantId.Should().Be("u-alice", "a graph without a tenant belongs to its owner's own");
        export.Agents[1].Definition["dsl"].Should().NotBeNull();
    }

    [Fact]
    public void Secrets_are_not_read__and_their_columns_are_reported()
    {
        var export = TestExports.Read();

        var model = JsonSerializer.Serialize(export);
        model.Should().NotContain("fixture-hash-not-real").And.NotContain("fixture-placeholder");
        export.Notes.Should().Contain(note => note.Table == "user" && note.Message.Contains("password holds 2 secret values", StringComparison.Ordinal));
        export.Notes.Should().Contain(note => note.Table == "tenant_llm" && note.Message.Contains("api_key holds 2 secret values", StringComparison.Ordinal));
        export.Notes.Should().Contain(note => note.Table == "user_canvas" && note.Message == "The graph cv-router holds 1 credentials of its tools, which were not read.");
    }

    [Fact]
    public void Deleted_rows_and_objects_outside_the_export_are_left_out_with_a_note()
    {
        var export = TestExports.Read();

        export.Notes.Should().Contain(note => note.Table == "user" && note.Message == "1 rows marked deleted were left out.");
        export.Notes.Should().Contain(note => note.Table == "knowledgebase" && note.Message == "1 rows marked deleted were left out.");
        export.Notes.Should().Contain(note => note.Table == "document" && note.Message.Contains("doc-escape", StringComparison.Ordinal) && note.Message.Contains("outside the export", StringComparison.Ordinal));
        export.Documents.Should().NotContain(document => document.Id == "doc-escape" || document.Id == "doc-deleted");
    }

    [Fact]
    public void Table_values_are_unescaped_as_the_batch_mode_writes_them()
    {
        var table = TabularFile.Parse("t", "a\tb\tc\td\te\r\nx\\ty\tNULL\t\\N\t\\\\N and \\nmore\t\\0end\nlast\n\n");

        table.Columns.Should().Equal("a", "b", "c", "d", "e");
        table.Rows.Should().HaveCount(2);
        var row = table.Rows[0];
        table.Value(row, "a").Should().Be("x\ty");
        table.Value(row, "b").Should().BeNull();
        table.Value(row, "c").Should().BeNull();
        table.Value(row, "d").Should().Be("\\N and \nmore", "an escaped backslash before N is text");
        table.Value(row, "E").Should().Be("\0end", "columns are found whatever their case");
        table.Value(table.Rows[1], "b").Should().BeNull("a short row has no value for the columns it leaves out");
        table.Has("missing").Should().BeFalse();
        table.Value(row, "missing").Should().BeNull();
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("a\t\tb\n", "without a name")]
    [InlineData("a\tb\n1\t2\t3\n", "has 3 values for 2 columns")]
    public void A_malformed_table_is_refused(string text, string message)
    {
        var parse = () => TabularFile.Parse("broken", text);

        parse.Should().Throw<ExportFormatException>().WithMessage($"*{message}*");
    }

    [Fact]
    public void An_export_the_reader_cannot_read_is_refused_with_what_is_wrong()
    {
        using var folder = new TemporaryExport();

        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*no manifest.json*");

        folder.Write("manifest.json", "not json");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*manifest.json is not JSON*");

        folder.Write("manifest.json", """{"format":"something else","mappingVersion":1}""");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*must say \"format\"*");

        folder.Write("manifest.json", """{"format":"prism.rag.migration.export","mappingVersion":2}""");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*mapping version 2; this tool reads version 1*");

        folder.Write("manifest.json", """{"format":"prism.rag.migration.export","mappingVersion":1}""");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*no tables/user.tsv*");

        folder.Write("tables/user.tsv", "id\tnickname\nu1\tOne\n");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*table user has no column email*");

        folder.Write("tables/user.tsv", "id\temail\nu1\tone@example.com\nNULL\ttwo@example.com\n");
        folder.Write("tables/tenant.tsv", "id\nu1\n");
        folder.Write("tables/user_tenant.tsv", "user_id\ttenant_id\trole\nu1\tu1\towner\n");
        folder.Write("tables/knowledgebase.tsv", "id\ttenant_id\tname\n");
        folder.Write("tables/document.tsv", "id\tkb_id\tname\n");
        Read(folder).Should().Throw<ExportFormatException>().WithMessage("*A row of the table user has no id*");

        folder.Write("tables/user.tsv", "id\temail\nu1\tone@example.com\n");
        var export = ExportReader.Read(folder.Path);
        export.Users.Should().ContainSingle().Which.Nickname.Should().Be("one@example.com", "a user without a nickname is named by the address");
        export.Tenants.Should().ContainSingle().Which.Name.Should().Be("u1");
        export.Memberships.Should().ContainSingle().Which.Id.Should().Be("u1:u1");
        export.Notes.Select(note => note.Table).Should().Contain(["tenant_llm", "file", "file2document", "dialog", "user_canvas"], "a missing optional table is noted");

        var missing = () => ExportReader.Read(System.IO.Path.Combine(folder.Path, "nowhere"));
        missing.Should().Throw<ExportFormatException>().WithMessage("*There is no export at*");
    }

    [Fact]
    public void Values_that_are_not_json_are_read_as_empty_with_a_note()
    {
        using var folder = new TemporaryExport();
        folder.Write("manifest.json", """{"format":"prism.rag.migration.export","mappingVersion":1}""");
        folder.Write("tables/user.tsv", "id\temail\nu1\tone@example.com\n");
        folder.Write("tables/tenant.tsv", "id\tname\nu1\tTeam\n");
        folder.Write("tables/user_tenant.tsv", "user_id\ttenant_id\trole\nu1\tu1\towner\n");
        folder.Write("tables/knowledgebase.tsv", "id\ttenant_id\tname\tparser_config\tparser_id\nkb1\tu1\tData\t{broken\t\n");
        folder.Write("tables/document.tsv", "id\tkb_id\tname\n");
        folder.Write("tables/dialog.tsv", "id\ttenant_id\tname\tkb_ids\tmeta_data_filter\nd1\tu1\tChat\t[broken\t{\"logic\":\"and\"}\n");

        var export = ExportReader.Read(folder.Path);

        export.Datasets.Single().Settings.Should().BeEmpty();
        export.Datasets.Single().Template.Should().Be("naive", "a dataset without a template has the source's default");
        export.Assistants.Single().DatasetIds.Should().BeEmpty();
        export.Assistants.Single().MetadataFilter.Should().BeTrue();
        export.Notes.Should().Contain(note => note.Message.Contains("parser_config of kb1 is not JSON", StringComparison.Ordinal));
        export.Notes.Should().Contain(note => note.Message.Contains("A list of ids is not JSON", StringComparison.Ordinal));
    }

    private static Func<SourceExport> Read(TemporaryExport folder) => () => ExportReader.Read(folder.Path);

    private sealed class TemporaryExport : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-export-");

        public string Path => _folder.FullName;

        public void Write(string relative, string text)
        {
            var path = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
