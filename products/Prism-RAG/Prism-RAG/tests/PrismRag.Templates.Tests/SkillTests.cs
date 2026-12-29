using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrismRag.Plugins.Compilation;
using PrismRag.Plugins.Enrichment;
using PrismRag.Templates.Skills;

namespace PrismRag.Templates.Tests;

/// <summary>A skill's files read as a version (L06, section 5.1; C4.6, <c>SkillVersionTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class SkillVersionTests
{
    private const string Skill = "---\nname: contract-review\ndescription: Reviews contracts.\n---\nRead the contract. See references/terms.md.\n";

    private static SkillFileContent File(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void The_same_folder__gives_the_same_version__and_a_changed_file_another()
    {
        var one = SkillPackage.Read("contract-review", [File("SKILL.md", Skill), File("references/terms.md", "Terms.")]);
        var again = SkillPackage.Read("contract-review", [File("references/terms.md", "Terms."), File("SKILL.md", Skill)]);
        var changed = SkillPackage.Read("contract-review", [File("SKILL.md", Skill), File("references/terms.md", "Other terms.")]);

        one.IsSuccess.Should().BeTrue();
        again.Value.Version.Should().Be(one.Value.Version, "the order the files come in is not part of the version");
        changed.Value.Version.Should().NotBe(one.Value.Version);
        one.Value.Version.Should().HaveLength(64);
        one.Value.Files.Single(file => file.Path == "SKILL.md").Role.Should().Be("skill");
        one.Value.Files.Single(file => file.Path == "references/terms.md").Role.Should().Be("resource");
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("/absolute.md")]
    [InlineData("a/../b.md")]
    [InlineData("a//b.md")]
    public void A_path_that_leaves_the_folder__is_refused(string path)
    {
        var read = SkillPackage.Read("contract-review", [File("SKILL.md", Skill), File(path, "x")]);

        read.IsFailure.Should().BeTrue();
        read.Error.Code.Should().Be("skill.invalid");
    }

    [Fact]
    public void A_folder_without_SKILL_md__or_whose_front_matter_names_another_skill__is_refused()
    {
        SkillPackage.Read("contract-review", [File("README.md", "x")]).Error.Message.Should().Contain("SKILL.md");
        SkillPackage.Read("other", [File("SKILL.md", Skill)]).Error.Message.Should().Contain("names the skill");
        SkillPackage.Read("contract-review", [File("SKILL.md", "no front matter")]).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_script_under_scripts__has_the_role_script()
    {
        var read = SkillPackage.Read("contract-review", [File("SKILL.md", Skill), File("scripts/normalise.py", "print(1)")]);

        read.Value.HasScripts.Should().BeTrue();
        read.Value.Files.Single(file => file.Path == "scripts/normalise.py").Role.Should().Be("script");
    }
}

/// <summary>The prompt a skill gives (L06, section 5.3; C4.6, <c>SkillPromptTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class SkillPromptTests
{
    private static SkillPackage Package(string instructions, params (string Path, byte[] Content)[] files) =>
        SkillPackage.Read("guide", [new SkillFileContent("SKILL.md", Encoding.UTF8.GetBytes("---\nname: guide\ndescription: A guide.\n---\n" + instructions)), .. files.Select(file => new SkillFileContent(file.Path, file.Content))]).Value;

    private static (string, byte[]) Text(string path, string text) => (path, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Instructions_come_first__then_the_named_resources_in_order_of_first_mention()
    {
        var package = Package("Use b.md, then a.md.", Text("a.md", "Alpha."), Text("b.md", "Bravo."), Text("unnamed.md", "Never."));

        var prompt = package.Prompt(4000);

        prompt.Prompt.Should().StartWith("Use b.md, then a.md.");
        prompt.Included.Should().Equal("b.md", "a.md");
        prompt.Prompt.IndexOf("<resource path=\"b.md\">", StringComparison.Ordinal).Should().BeLessThan(prompt.Prompt.IndexOf("<resource path=\"a.md\">", StringComparison.Ordinal));
        prompt.Prompt.Should().NotContain("Never.", "a resource the instructions do not name is not included");
    }

    [Fact]
    public void A_resource_that_does_not_fit__is_named_as_left_out__and_binary_files_are_never_included()
    {
        var package = Package("Read big.md and picture.png.", Text("big.md", new string('x', 4000)), ("picture.png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }));

        var prompt = package.Prompt(50);

        prompt.Included.Should().BeEmpty();
        prompt.Omitted.Should().Contain(note => note.Contains("big.md") && note.Contains("did not fit"));
        prompt.Omitted.Should().Contain(note => note.Contains("picture.png") && note.Contains("not text"));
        prompt.Prompt.Should().Be("Read big.md and picture.png.");
    }

    [Fact]
    public void The_prompt__is_the_same_for_the_same_version_and_budget()
    {
        var package = Package("Use a.md.", Text("a.md", "Alpha."));

        package.Prompt(100).Should().BeEquivalentTo(package.Prompt(100));
    }
}

/// <summary>
/// Each built-in skill is the prompt it was taken from, byte for byte (C4.6, <c>EnricherPromptParityTests</c>), so that an
/// enricher given its built-in skill sends what it sent from its constant. The constants are compared as committed, with
/// line feeds.
/// </summary>
[Trait("Category", "Unit")]
public sealed class EnricherPromptParityTests
{
    public static TheoryData<string, string> Pairs { get; } = new()
    {
        { "builtin/keywords", EnrichmentPrompts.Keywords },
        { "builtin/questions", EnrichmentPrompts.Questions },
        { "builtin/tags", EnrichmentPrompts.Tags },
        { "builtin/summary", EnrichmentPrompts.ChunkSummary },
        { "builtin/document-summary", EnrichmentPrompts.DocumentSummary },
        { "builtin/metadata-fields", EnrichmentPrompts.Metadata },
        { "builtin/claims", ClaimPrompts.Claims },
        { "builtin/entities-and-relations", GraphPrompts.Extract },
        { "builtin/timeline-events", TimelinePrompts.Events },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void The_built_in_skill__is_its_prompt_byte_for_byte(string skill, string constant)
    {
        var package = new BuiltInSkills().All[skill];

        package.Prompt(4000).Prompt.Should().Be(constant.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Every_enricher__names_a_built_in_skill_for_each_of_its_prompts()
    {
        var skills = new BuiltInSkills().All;
        IReadOnlyList<PrismRag.Abstractions.Documents.IChunkEnricher> enrichers = [new KeywordEnricher(), new QuestionEnricher(), new SummaryEnricher(), new MetadataEnricher(), new TagEnricher(NSubstitute.Substitute.For<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>())];

        enrichers.SelectMany(enricher => enricher.Descriptor.Skills.Values).Should().OnlyContain(skill => skills.ContainsKey(skill));
        enrichers.Should().OnlyContain(enricher => enricher.Descriptor.Skills.ContainsKey("prompt"));
    }
}

/// <summary>The skill routes and who reads what (C4.6, <c>SkillAccessTests</c>).</summary>
[Trait("Category", "Component")]
public sealed class SkillAccessTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    [Fact]
    public async Task A_tenant_reads_its_own_skills_and_the_built_in_ones__never_another_tenant_s()
    {
        using var author = fixture.NewTenant(out _);
        using var other = fixture.NewTenant(out _);
        var name = Templates.Name("review");

        var (status, put) = await PutAsync(author, name, ("SKILL.md", $"---\nname: {name}\ndescription: Reviews supplier contracts for renewal terms.\n---\nRead references/terms.md first.\n"), ("references/terms.md", "Renewal terms."));
        var (_, again) = await PutAsync(author, name, ("references/terms.md", "Renewal terms."), ("SKILL.md", $"---\nname: {name}\ndescription: Reviews supplier contracts for renewal terms.\n---\nRead references/terms.md first.\n"));
        var version = put.GetProperty("version").GetString()!;
        var (_, found) = await Templates.SendAsync(author, HttpMethod.Get, "api/v1/skills?q=supplier");
        var (_, prompt) = await Templates.SendAsync(author, HttpMethod.Get, $"api/v1/skills/{name}/versions/{version}/prompt?budget=1000");
        var (hidden, _) = await Templates.SendAsync(other, HttpMethod.Get, $"api/v1/skills/{name}/versions/{version}");
        var (_, list) = await Templates.SendAsync(other, HttpMethod.Get, "api/v1/skills");
        var (builtIn, keywords) = await Templates.SendAsync(other, HttpMethod.Get, "api/v1/skills/builtin/keywords/versions/latest");
        using var file = await author.Http.GetAsync(new Uri($"api/v1/skills/{name}/versions/{version}/files/references/terms.md", UriKind.Relative), Templates.Cancellation);

        status.Should().Be(HttpStatusCode.OK, put.ToString());
        put.GetProperty("created").GetBoolean().Should().BeTrue();
        again.GetProperty("created").GetBoolean().Should().BeFalse("the same files are the same version");
        again.GetProperty("version").GetString().Should().Be(version);
        found.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Contain(name);
        prompt.GetProperty("prompt").GetString().Should().Contain("Renewal terms.");
        prompt.GetProperty("included")[0].GetString().Should().Be("references/terms.md");
        hidden.Should().Be(HttpStatusCode.NotFound);
        list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().NotContain(name).And.Contain("builtin/keywords");
        builtIn.Should().Be(HttpStatusCode.OK);
        keywords.GetProperty("files").EnumerateArray().Should().Contain(entry => entry.GetProperty("path").GetString() == "SKILL.md");
        (await file.Content.ReadAsStringAsync(Templates.Cancellation)).Should().Be("Renewal terms.");
    }

    [Fact]
    public async Task A_folder_with_a_bad_path_or_without_SKILL_md__is_refused()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("bad");

        var (noSkill, problem) = await PutAsync(author, name, ("README.md", "x"));

        noSkill.Should().Be(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().Should().Be("skill.invalid");
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PutAsync(PrismRag.Client.PrismRagClient client, string name, params (string Path, string Text)[] files)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (path, text) in files)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
            form.Add(content, "files", path);
        }

        using var response = await client.Http.PutAsync(new Uri($"api/v1/skills/{name}/versions", UriKind.Relative), form, Templates.Cancellation);
        var body = await response.Content.ReadAsStringAsync(Templates.Cancellation);
        return (response.StatusCode, body.Length == 0 ? default : JsonElement.Parse(body));
    }
}
