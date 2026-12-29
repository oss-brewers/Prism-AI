using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Configuration;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Skills;

namespace Prism.Studio.Runtime.Tests;

/// <summary>A skill's version held as blobs, as the catalogue stores it: each file under its hash, and the list under the version.</summary>
internal sealed class SkillBlobs
{
    public const string Name = "refund-rules";

    public const string Description = "Works out a refund from the rules of the shop.";

    public const string Document = "---\nname: refund-rules\ndescription: Works out a refund from the rules of the shop.\n---\n# Refunds\nRead rates.md, then run scripts/total.py.\n";

    // The fake sandbox's directives: print an input, print a file copied in beside the script, return the input.
    public const string Script = "input amount\nread rates.md\nreturn-input amount";

    public SkillBlobs(bool withScript = true)
    {
        var files = new Dictionary<string, string> { ["SKILL.md"] = Document, ["rates.md"] = "Ten per cent off after thirty days." };
        if (withScript)
        {
            files["scripts/total.py"] = Script;
        }

        var entries = new List<SkillFileEntry>();
        foreach (var (path, text) in files)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Blobs[hash] = bytes;
            entries.Add(new SkillFileEntry(path, hash));
        }

        var list = SkillFormat.VersionList(entries);
        Version = SkillFormat.VersionOf(list);
        Blobs[Version] = list;
    }

    public Dictionary<string, byte[]> Blobs { get; } = new(StringComparer.Ordinal);

    public string Version { get; }

    public SkillPlan Plan => new(Name, Version) { Description = Description };
}

/// <summary>A reader of artefacts and blobs in memory, counting the blobs it opens.</summary>
internal sealed class BlobReader(SkillBlobs skill, params PublishedArtefact[] artefacts) : IPublishedArtifactReader
{
    public List<string> Opened { get; } = [];

    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct) =>
        ValueTask.FromResult(artefacts.FirstOrDefault(a => a.Workspace == workspace && a.Ref == reference));

    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct) => ValueTask.FromResult<PublishedArtefact?>(null);

    public ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct)
    {
        lock (Opened)
        {
            Opened.Add(hash);
        }

        return ValueTask.FromResult<Stream?>(workspace == Plans.Acme && skill.Blobs.TryGetValue(hash, out var bytes) ? new MemoryStream(bytes, writable: false) : null);
    }
}

/// <summary>T8.4: the skills source over the artefact reader's blobs: listing reads no body; a skill's instructions and files are read when asked; a
/// resource outside the version's list is not served; a list that does not hash to its version is refused; scripts only with a sandbox.</summary>
public sealed class StudioSkillsSourceTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly SandboxPlan Sandbox = new("py", new string('a', 64)) { Isolation = "UserSpaceKernel" };

    [Fact]
    public async Task Listing_reads_no_body()
    {
        var skill = new SkillBlobs();
        var reader = new BlobReader(skill);
        var provider = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], Sandbox, reader);

        var listed = await provider.Source.GetSkillsAsync(new AgentSkillsSourceContext(NSubstitute.Substitute.For<AIAgent>(), null), Ct);

        listed.Should().ContainSingle().Which.Frontmatter.Description.Should().Be(SkillBlobs.Description);
        reader.Opened.Should().BeEmpty();
    }

    [Fact]
    public async Task A_skills_instructions_are_read_when_loaded_with_its_files_listed()
    {
        var skill = new SkillBlobs();
        var reader = new BlobReader(skill);
        var source = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], Sandbox, reader).Source;

        var content = await source.Find(SkillBlobs.Name)!.GetContentAsync(Ct);

        content.Should().StartWith("# Refunds").And.NotContain("description:").And.Contain("- rates.md").And.Contain("- scripts/total.py");
        reader.Opened.Should().Equal(skill.Version, skill.Blobs.Single(b => Encoding.UTF8.GetString(b.Value) == SkillBlobs.Document).Key);
    }

    [Fact]
    public async Task A_resource_outside_the_versions_list_is_not_served()
    {
        var skill = new SkillBlobs();
        var source = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], Sandbox, new BlobReader(skill)).Source;
        var found = source.Find(SkillBlobs.Name)!;

        (await (await found.GetResourceAsync("rates.md", Ct))!.ReadAsync(null, Ct)).Should().Be("Ten per cent off after thirty days.");
        (await found.GetResourceAsync("secrets.md", Ct)).Should().BeNull();
        (await found.GetResourceAsync("../rates.md", Ct)).Should().BeNull();
        (await found.GetResourceAsync("scripts/total.py", Ct)).Should().BeNull("a script is run, not read");
    }

    [Fact]
    public async Task Without_a_sandbox_no_script_is_offered_or_listed()
    {
        var skill = new SkillBlobs();
        var provider = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], sandbox: null, new BlobReader(skill));
        var found = provider.Source.Find(SkillBlobs.Name)!;

        (await found.GetScriptAsync("scripts/total.py", Ct)).Should().BeNull();
        (await found.GetContentAsync(Ct)).Should().Contain("- rates.md").And.NotContain(StudioSkills.RunScriptTool).And.NotContain("- scripts/total.py");
        provider.Tools.Describe().Select(t => t.Name).Should().Equal(StudioSkills.LoadSkillTool, StudioSkills.ReadResourceTool);
    }

    [Fact]
    public async Task A_list_that_does_not_hash_to_its_version_is_refused()
    {
        var skill = new SkillBlobs();
        skill.Blobs[skill.Version] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(skill.Blobs[skill.Version]) + new string('b', 64) + "  extra.md\n");
        var source = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], Sandbox, new BlobReader(skill)).Source;

        var load = async () => await source.Find(SkillBlobs.Name)!.GetContentAsync(Ct);

        (await load.Should().ThrowAsync<ToolException>()).Which.Message.Should().Contain("does not match");
    }

    [Fact]
    public void The_script_tool_is_state_changing_and_needs_a_sandbox()
    {
        var skill = new SkillBlobs();
        var tools = StudioSkills.ProviderFor(Plans.Acme, [skill.Plan], Sandbox, new BlobReader(skill)).Tools.Describe();

        tools.Single(t => t.Name == StudioSkills.LoadSkillTool).Risk.Should().Be(ToolRisk.ReadOnly);
        tools.Single(t => t.Name == StudioSkills.ReadResourceTool).Risk.Should().Be(ToolRisk.ReadOnly);
        var run = tools.Single(t => t.Name == StudioSkills.RunScriptTool);
        run.Risk.Should().Be(ToolRisk.StateChanging);
        run.RequiresSandbox.Should().BeTrue();
    }
}

/// <summary>T8.4, runtime: an agent with a skill is told of it, loads it when the scripted model asks, and runs its script in the fake sandbox, with
/// the skill's files copied in, under the approval policy for the script's risk; without a sandbox the script is not offered.</summary>
[Trait("Category", "Runtime")]
public sealed class SkillAgentRuntimeTests
{
    private static PublishedArtefact Agent(SkillBlobs skill, bool sandbox) => Plans.Artefact(Plans.Minimal(p =>
    {
        p["model"] = new JsonObject { ["target"] = "scripted/chat" };
        p["skills"] = new JsonArray(new JsonObject { ["name"] = SkillBlobs.Name, ["version"] = skill.Version, ["description"] = SkillBlobs.Description });
        if (sandbox)
        {
            p["sandbox"] = new JsonObject { ["profile"] = "py", ["hash"] = new string('a', 64), ["isolation"] = "UserSpaceKernel" };
        }
    }));

    [Fact]
    public async Task An_agent_loads_its_skill_and_runs_its_script_in_the_sandbox_after_approval()
    {
        var ct = TestContext.Current.CancellationToken;
        var skill = new SkillBlobs();
        var artefact = Agent(skill, sandbox: true);
        var reader = new BlobReader(skill, artefact);
        var sandboxes = new FakeSandboxProvider();
        sandboxes.Descriptor = sandboxes.Descriptor with { Languages = ["python"] };
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat",
                ScriptedResponse.WithToolCall(StudioSkills.LoadSkillTool, new Dictionary<string, object?> { ["skill"] = SkillBlobs.Name }),
                ScriptedResponse.WithToolCall(StudioSkills.RunScriptTool, new Dictionary<string, object?>
                {
                    ["skill"] = SkillBlobs.Name,
                    ["script"] = "scripts/total.py",
                    ["arguments"] = new Dictionary<string, object?> { ["amount"] = 42 },
                }),
                ScriptedResponse.WithText("The refund is 42."))
            .WithOptions(o => o.Approvals.Rules.Add(new DeploymentApprovalRule { MinimumRisk = ToolRisk.StateChanging, Approvers = ["group:deciders"] }))
            .WithServices(s =>
            {
                s.AddSingleton<ISandboxProvider>(sandboxes);
                s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => reader));
            })
            .BuildAsync(ct);
        host.Approver.Approve(StudioSkills.RunScriptTool);

        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Refund 42?")] }, ct);

        run.Status.Should().Be(Prism.Agents.Runs.RunStatus.Completed, run.Result.Error?.Message);
        run.Output.Should().Be("The refund is 42.");
        var first = host.Model("chat").Requests[0];
        first.Options!.Tools!.Select(t => t.Name).Should().Contain([StudioSkills.LoadSkillTool, StudioSkills.ReadResourceTool, StudioSkills.RunScriptTool]);
        first.Messages.Select(m => m.Text).Should().Contain(t => t.Contains("<name>refund-rules</name>", StringComparison.Ordinal) && t.Contains(SkillBlobs.Description, StringComparison.Ordinal));
        Results(host, 1).Should().Contain("# Refunds").And.Contain("scripts/total.py");
        Results(host, 2).Should().Contain("42").And.Contain("Ten per cent off after thirty days.");
        host.Approver.Requests.Should().Equal(StudioSkills.RunScriptTool);
        run.ShouldHaveEmitted<Prism.Agents.Events.ApprovalRequestedEvent>();
        sandboxes.Acquired.Should().ContainSingle().Which.Language.Should().Be("python");
    }

    [Fact]
    public async Task Without_a_sandbox_the_script_is_absent_and_no_body_is_read_until_asked()
    {
        var ct = TestContext.Current.CancellationToken;
        var skill = new SkillBlobs();
        var artefact = Agent(skill, sandbox: false);
        var reader = new BlobReader(skill, artefact);
        await using var host = await AgentTestHost.Create().WithTenant("acme")
            .WithModel("chat", ScriptedResponse.WithText("Ask me about refunds."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => reader)))
            .BuildAsync(ct);

        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Hello")] }, ct);

        run.Output.Should().Be("Ask me about refunds.");
        host.Model("chat").Requests[0].Options!.Tools!.Select(t => t.Name).Should().Equal(StudioSkills.LoadSkillTool, StudioSkills.ReadResourceTool);
        reader.Opened.Should().BeEmpty("the model was told the skill's name and description, from the plan");
    }

    private static string Results(AgentTestHost host, int request) =>
        string.Join('\n', host.Model("chat").Requests[request].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.Result?.ToString()));
}
