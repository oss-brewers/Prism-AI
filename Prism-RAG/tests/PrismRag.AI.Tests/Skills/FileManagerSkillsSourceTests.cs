using System.Text.Json;
using Microsoft.Agents.AI;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Skills;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Skills;

/// <summary>
/// The skills source over skill spaces (FR-TOOL-030): a skill is discovered from its index entry alone, its instructions
/// and resources are read only when the model asks for them, and its scripts run only in the selected code sandbox.
/// </summary>
[Trait("Category", "Unit")]
public sealed class FileManagerSkillsSourceTests
{
    private static readonly Guid _space = Guid.Parse("019a0000-0000-7000-8000-000000000101");
    private static readonly Guid _other = Guid.Parse("019a0000-0000-7000-8000-000000000102");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static SkillDescriptor Pdf => new(_space, "pdf-forms", "Fills PDF forms. Use it when the user gives a form to fill.", "pdf-forms")
    {
        Resources = ["reference.md", "fields/schema.json"],
        Scripts = ["scripts/fill.py", "scripts/check.js", "scripts/legacy.sh"],
        License = "Apache-2.0",
    };

    [Fact]
    public async Task A_skill__is_discovered_from_its_index_entry__without_reading_any_of_its_files()
    {
        var reader = new FakeSkillReader(Pdf);
        using var source = new FileManagerSkillsSource([_space], reader, Sandbox(null));

        var skills = await source.GetSkillsAsync(Context(), Cancellation);

        var skill = skills.Should().ContainSingle().Subject;
        skill.Frontmatter.Name.Should().Be("pdf-forms");
        skill.Frontmatter.Description.Should().StartWith("Fills PDF forms.");
        skill.Frontmatter.License.Should().Be("Apache-2.0");
        reader.Lists.Should().ContainSingle().Which.Should().Equal(_space);
        reader.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_skill_s_instructions__are_loaded_on_demand__once__with_its_resources_and_scripts_listed()
    {
        var reader = new FakeSkillReader(Pdf) { Files = { ["pdf-forms/SKILL.md"] = "---\nname: pdf-forms\ndescription: Fills PDF forms.\n---\n# PDF forms\n\nRead the form, then fill it.\n" } };
        using var source = new FileManagerSkillsSource([_space], reader, Sandbox(null));
        var skill = (await source.GetSkillsAsync(Context(), Cancellation)).Single();

        var content = await skill.GetContentAsync(Cancellation);
        var again = await skill.GetContentAsync(Cancellation);

        content.Should().StartWith("# PDF forms").And.Contain("Read the form, then fill it.").And.NotContain("description:");
        content.Should().Contain("- reference.md").And.Contain("- fields/schema.json").And.Contain("- scripts/fill.py");
        again.Should().BeSameAs(content);
        reader.Reads.Should().Equal((_space, "pdf-forms/SKILL.md"));
    }

    [Fact]
    public async Task A_skill_whose_file_is_gone__says_so_when_it_is_loaded()
    {
        var skill = (await new FileManagerSkillsSource([_space], new FakeSkillReader(Pdf), Sandbox(null)).GetSkillsAsync(Context(), Cancellation)).Single();

        (await skill.GetContentAsync(Cancellation)).Should().Contain("has no SKILL.md any more");
    }

    [Fact]
    public async Task A_resource__is_read_when_asked_for__and_only_one_the_index_lists()
    {
        var reader = new FakeSkillReader(Pdf) { Files = { ["pdf-forms/reference.md"] = "Field names are case-sensitive." } };
        var skill = (await new FileManagerSkillsSource([_space], reader, Sandbox(null)).GetSkillsAsync(Context(), Cancellation)).Single();

        var resource = await skill.GetResourceAsync("reference.md", Cancellation);
        var text = await resource!.ReadAsync(null, Cancellation);
        var unlisted = await skill.GetResourceAsync("../secrets.txt", Cancellation);
        var gone = await (await skill.GetResourceAsync("fields/schema.json", Cancellation))!.ReadAsync(null, Cancellation);

        text.Should().Be("Field names are case-sensitive.");
        unlisted.Should().BeNull();
        gone.Should().BeOfType<string>().Which.Should().Contain("not in the skill's folder");
    }

    [Fact]
    public async Task A_script__runs_only_in_the_sandbox__in_the_language_of_its_extension__with_the_arguments_as_inputs()
    {
        var sandbox = new FakeSandbox().Reply(new SandboxResult(0, "filled 3 fields", string.Empty) { Result = "{\"fields\":3}" });
        var reader = new FakeSkillReader(Pdf) { Files = { ["pdf-forms/scripts/fill.py"] = "print('filled')" } };
        var skill = (await new FileManagerSkillsSource([_space], reader, Sandbox(sandbox)).GetSkillsAsync(Context(), Cancellation)).Single();
        var script = await skill.GetScriptAsync("scripts/fill.py", Cancellation);

        var result = await script!.RunAsync(skill, JsonSerializer.SerializeToElement(new { form = "tax.pdf", pages = 2 }), null, Cancellation);

        var request = sandbox.Requests.Should().ContainSingle().Subject;
        (request.Language, request.Code).Should().Be(("python", "print('filled')"));
        request.Inputs.Should().BeEquivalentTo(new Dictionary<string, string> { ["form"] = "\"tax.pdf\"", ["pages"] = "2" });
        result.Should().BeEquivalentTo(new SkillScriptResult(0, "filled 3 fields", string.Empty, "{\"fields\":3}", false));
    }

    [Fact]
    public async Task Without_a_sandbox__a_script_does_not_run__and_the_model_is_told_why()
    {
        var reader = new FakeSkillReader(Pdf) { Files = { ["pdf-forms/scripts/fill.py"] = "print('filled')" } };
        var skill = (await new FileManagerSkillsSource([_space], reader, Sandbox(null)).GetSkillsAsync(Context(), Cancellation)).Single();
        var unconfigured = (await new FileManagerSkillsSource([_space], reader, null).GetSkillsAsync(Context(), Cancellation)).Single();

        var result = await (await skill.GetScriptAsync("scripts/fill.py", Cancellation))!.RunAsync(skill, null, null, Cancellation);
        var noAccess = await (await unconfigured.GetScriptAsync("scripts/fill.py", Cancellation))!.RunAsync(unconfigured, null, null, Cancellation);

        result.Should().BeOfType<string>().Which.Should().Contain("no code sandbox is configured");
        noAccess.Should().BeOfType<string>().Which.Should().Contain("no code sandbox is configured");
        reader.Reads.Should().BeEmpty("the script's text is not read when it cannot run");
    }

    [Fact]
    public async Task A_script_in_a_language_the_sandbox_or_the_skill_format_does_not_run__does_not_run()
    {
        var sandbox = new PythonOnlySandbox();
        var reader = new FakeSkillReader(Pdf) { Files = { ["pdf-forms/scripts/check.js"] = "console.log(1)" } };
        var skill = (await new FileManagerSkillsSource([_space], reader, Sandbox(sandbox)).GetSkillsAsync(Context(), Cancellation)).Single();

        var javascript = await (await skill.GetScriptAsync("scripts/check.js", Cancellation))!.RunAsync(skill, null, null, Cancellation);
        var shell = await (await skill.GetScriptAsync("scripts/legacy.sh", Cancellation))!.RunAsync(skill, null, null, Cancellation);
        var unlisted = await skill.GetScriptAsync("scripts/other.py", Cancellation);
        var missing = await (await skill.GetScriptAsync("scripts/fill.py", Cancellation))!.RunAsync(skill, null, null, Cancellation);

        javascript.Should().BeOfType<string>().Which.Should().Contain("does not run javascript");
        shell.Should().BeOfType<string>().Which.Should().Contain("not in a language the sandbox runs");
        unlisted.Should().BeNull();
        missing.Should().BeOfType<string>().Which.Should().Contain("not in the skill's folder");
        sandbox.Runs.Should().Be(0);
    }

    [Fact]
    public async Task Skills_of_several_spaces__keep_the_first_of_a_name()
    {
        var reader = new FakeSkillReader(Pdf, Pdf with { SpaceId = _other, Description = "Another." }, new SkillDescriptor(_other, "csv-tidy", "Tidies CSV files.", string.Empty));
        using var source = new FileManagerSkillsSource([_space, _other], reader, null);

        var skills = await source.GetSkillsAsync(Context(), Cancellation);

        skills.Select(skill => (skill.Frontmatter.Name, skill.Frontmatter.Description)).Should().Equal(("pdf-forms", Pdf.Description), ("csv-tidy", "Tidies CSV files."));
    }

    [Fact]
    public async Task The_provider__offers_the_skills_tools__and_names_each_skill_to_the_model()
    {
        using var provider = FileManagerSkillsSource.ProviderFor([_space], new FakeSkillReader(Pdf), null);
        var agent = new ChatClientAgent(new PrismRag.Testing.Models.ScriptedChatClient(), new ChatClientAgentOptions { AIContextProviders = [provider] });

        var context = await provider.InvokingAsync(new AIContextProvider.InvokingContext(agent, await agent.CreateSessionAsync(Cancellation), new AIContext()), Cancellation);

        context.Tools!.Select(tool => tool.Name).Should().Contain([AgentSkillsProvider.LoadSkillToolName, AgentSkillsProvider.ReadSkillResourceToolName, AgentSkillsProvider.RunSkillScriptToolName]);
        context.Tools!.Single(tool => tool.Name == AgentSkillsProvider.RunSkillScriptToolName).GetType().Name.Should().Contain("Approval", "a script runs code, so it asks for approval");
        context.Tools!.Single(tool => tool.Name == AgentSkillsProvider.LoadSkillToolName).GetType().Name.Should().NotContain("Approval");
        context.Instructions.Should().Contain("pdf-forms");
    }

    [Theory]
    [InlineData("---\nname: pdf-forms\ndescription: \"Fills forms: PDF ones.\"\nlicense: MIT\n---\nBody", "pdf-forms", "Fills forms: PDF ones.", "Body")]
    [InlineData("---\r\nname: 'x'\r\ndescription: >\r\n  Folded\r\n  over lines\r\n---\r\n\r\nText", "x", "Folded over lines", "\nText")]
    [InlineData("No front matter", null, null, "No front matter")]
    [InlineData("---\nname: open\n", "open", null, "---\nname: open\n")]
    public void A_skill_document__splits_into_front_matter_and_instructions(string text, string? name, string? description, string body)
    {
        var front = SkillDocument.FrontMatter(text);

        front.GetValueOrDefault("name").Should().Be(name);
        front.GetValueOrDefault("description").Should().Be(description);
        SkillDocument.Body(text).Should().Be(body);
    }

    [Theory]
    [InlineData("scripts/fill.py", "python")]
    [InlineData("a.JS", "javascript")]
    [InlineData("b.mjs", "javascript")]
    [InlineData("c.sh", null)]
    [InlineData("README", null)]
    public void A_script_s_language__comes_from_its_extension(string path, string? language) =>
        SkillScripts.LanguageOf(path).Should().Be(language);

    [Fact]
    public void A_file_of_a_skill__is_named_under_the_space_by_the_skill_s_folder() =>
        (Pdf.PathOf("SKILL.md"), (Pdf with { Folder = string.Empty }).PathOf("SKILL.md")).Should().Be(("pdf-forms/SKILL.md", "SKILL.md"));

    private static AgentSkillsSourceContext Context() => new(new ChatClientAgent(new PrismRag.Testing.Models.ScriptedChatClient()), null!);

    private static FixedSandbox Sandbox(ICodeSandbox? sandbox) => new(sandbox);

    private sealed class FixedSandbox(ICodeSandbox? sandbox) : ISandboxAccess
    {
        public Task<ICodeSandbox?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(sandbox);
    }

    private sealed class PythonOnlySandbox : ICodeSandbox
    {
        public int Runs { get; private set; }

        public SandboxDescriptor Descriptor { get; } = new() { Id = "python", DisplayName = "Python", Languages = ["python"] };

        public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(new SandboxResult(0, string.Empty, string.Empty));
        }

        public Task<PrismRag.Abstractions.Operations.HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(PrismRag.Abstractions.Operations.HealthReport.Healthy);
    }
}

/// <summary>A skill space reader of a test: its skills, its files by path, and what it was asked.</summary>
internal sealed class FakeSkillReader(params SkillDescriptor[] skills) : ISkillSpaceReader
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public List<IReadOnlyList<Guid>> Lists { get; } = [];

    public List<(Guid Space, string Path)> Reads { get; } = [];

    public Task<IReadOnlyList<SkillDescriptor>> ListAsync(IReadOnlyList<Guid> spaces, CancellationToken cancellationToken)
    {
        Lists.Add(spaces);
        return Task.FromResult<IReadOnlyList<SkillDescriptor>>([.. skills.Where(skill => spaces.Contains(skill.SpaceId))]);
    }

    public Task<string?> ReadAsync(Guid space, string path, CancellationToken cancellationToken)
    {
        Reads.Add((space, path));
        return Task.FromResult(Files.GetValueOrDefault(path));
    }
}
