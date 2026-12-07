using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.AI.Canvas;
using PrismRag.AI.Skills;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>
/// The Agent node's skill spaces (FR-TOOL-030): the model is told the skills of the spaces the node is given, and loads
/// one when the task needs it; a node without skill spaces gets no skills tools.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AgentNodeSkillsTests
{
    private static readonly Guid _space = IdFactory.System.NewGuid();

    [Fact]
    public async Task An_agent_with_a_skill_space__is_told_its_skills__and_loads_one_when_it_calls_for_it()
    {
        var reader = new Skills(new SkillDescriptor(_space, "refunds", "Handles refund requests. Use it when a customer asks for money back.", "refunds"))
        {
            Text = "---\nname: refunds\ndescription: Handles refund requests.\n---\nCheck the order date first.",
        };
        using var chat = new ScriptedChatClient().CallTool("load_skill", new Dictionary<string, object?> { ["skillName"] = "refunds" }).Reply("Refund approved.");

        var run = await RunAsync(reader, chat, new { skillSpaces = new[] { _space.ToString(), "not-an-id" }, history = false });

        run.Failures.Should().BeEmpty();
        var first = chat.Requests[0];
        first.Options!.Tools!.Select(tool => tool.Name).Should().Contain("load_skill");
        (first.Options.Instructions + string.Join("\n", first.Messages.Select(message => message.Text))).Should().Contain("refunds");
        reader.Listed.Should().ContainSingle().Which.Should().Equal(_space);
        reader.Read.Should().Equal("refunds/SKILL.md");
        chat.Requests[1].Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("Check the order date first.");
        run.Outputs("agent").GetProperty("content").GetString().Should().Be("Refund approved.");
    }

    [Fact]
    public async Task An_agent_without_skill_spaces__has_no_skills_tools()
    {
        var reader = new Skills();
        using var chat = new ScriptedChatClient().Reply("Hello.");

        var run = await RunAsync(reader, chat, new { history = false });

        run.Failures.Should().BeEmpty();
        (chat.Requests[0].Options?.Tools ?? []).Select(tool => tool.Name).Should().NotContain("load_skill");
        reader.Listed.Should().BeEmpty();
    }

    [Fact]
    public void The_skill_spaces_of_a_configuration__are_its_ids__each_once() =>
        AgentNodeFactory.SkillSpaces(System.Text.Json.JsonSerializer.SerializeToElement(new { skillSpaces = new[] { _space.ToString(), "x", _space.ToString(), string.Empty } })).Should().Equal(_space);

    private static async Task<RunResult> RunAsync(Skills reader, IChatClient chat, object config)
    {
        await using var services = ModelServices.Build(new FakeModels(chat), collection => collection.AddSingleton<ISkillSpaceReader>(reader));
        return await NodesHarness.RunAsync(Canvas([Begin(), Node("agent", "agent", config)], [Edge("begin", "agent")]), new AgentRunInput { Query = "I want my money back." }, services: services);
    }

    private sealed class Skills(params SkillDescriptor[] skills) : ISkillSpaceReader
    {
        public string? Text { get; init; }

        public List<IReadOnlyList<Guid>> Listed { get; } = [];

        public List<string> Read { get; } = [];

        public Task<IReadOnlyList<SkillDescriptor>> ListAsync(IReadOnlyList<Guid> spaces, CancellationToken cancellationToken)
        {
            Listed.Add(spaces);
            return Task.FromResult<IReadOnlyList<SkillDescriptor>>(skills);
        }

        public Task<string?> ReadAsync(Guid space, string path, CancellationToken cancellationToken)
        {
            Read.Add(path);
            return Task.FromResult(Text);
        }
    }
}
