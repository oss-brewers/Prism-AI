using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;

namespace Prism.Studio.Runtime.Tests;

/// <summary>A team's flow plan as the team compiler wrote it beside its golden canvas (T6.3, T7.7), run on a bare workflow where scripted
/// members answer for Prism-Agents: the patterns are plans of nodes that exist, so what is proved here is that those nodes carry them.</summary>
internal static class TeamRig
{
    /// <summary>The entry flow plan of a golden team, as committed, to change before it runs.</summary>
    public static JsonObject Golden(string name) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "canvases", name + ".plan.json")))!.AsArray()[0]!.AsObject().DeepClone().AsObject();

    /// <summary>A node of a plan, at any depth.</summary>
    public static JsonObject Node(JsonObject plan, string id) => Nodes(plan["graph"]!.AsObject()).Single(n => (string?)n["id"] == id);

    private static IEnumerable<JsonObject> Nodes(JsonObject graph) =>
        graph["nodes"]!.AsArray().Select(n => n!.AsObject()).SelectMany(n => n["body"] is JsonObject body ? [n, .. Nodes(body)] : new[] { n });

    /// <summary>Runs a plan to its end with members that answer by <paramref name="member"/>; the events, and the result the flow yielded.</summary>
    public static async Task<(List<WorkflowEvent> Events, JsonElement? Result)> RunAsync(JsonObject plan, Func<string, string, AgentNodeReply> member, string query = "Write it")
    {
        var read = FlowPlanReader.Read(JsonSerializer.SerializeToUtf8Bytes(plan));
        var services = new ServiceCollection().AddStudioNodes();
        services.AddSingleton<IWorkflowNodeFactory, AgentNodeFactory>();
        services.AddSingleton<IContainerNodeCompiler>(new Members(member));
        services.AddSingleton(FlowLimits.Of(read.Limits, null));
        await using var provider = services.BuildServiceProvider();
        var run = new RunActivationContext(new RunId("run_team"), Plans.Acme, EnvironmentVariables.Empty);
        var workflow = provider.GetRequiredService<FlowWiring>().Wire(read, "1.0.0", Plans.Acme, provider, run).Workflow;

        var events = new List<WorkflowEvent>();
        await using var running = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, new AgentRunInput { Query = query }.ToJson(), cancellationToken: FlowRig.Ct);
        await foreach (var e in running.WatchStreamAsync(FlowRig.Ct))
        {
            events.Add(e);
        }

        var output = events.OfType<WorkflowOutputEvent>().LastOrDefault();
        return (events, output?.Data is { } data ? JsonSerializer.SerializeToElement(data) : null);
    }

    /// <summary>The members that completed, in order.</summary>
    public static List<string> Spoke(List<WorkflowEvent> events, params string[] members) =>
        [.. events.OfType<NodeCompletedEvent>().Where(e => members.Contains(e.NodeId)).Select(e => e.NodeId)];

    public static AgentNodeReply Says(string text, long tokens = 10, JsonElement? structured = null) =>
        new() { Run = "wf-" + text.GetHashCode(StringComparison.Ordinal), Text = text, Structured = structured, InputTokens = tokens / 2, OutputTokens = tokens - (tokens / 2), Cost = 0.01m };

    // Stands in for Prism-Agents' node: each agent node's call is answered by the script, with the node and the message it was sent.
    private sealed class Members(Func<string, string, AgentNodeReply> member) : IContainerNodeCompiler
    {
        public string TypeId => AgentNodeFactory.TypeIdValue;

        public ContainerBinding Compile(ContainerCompilation compilation)
        {
            var answer = new Answer(AgentNodeCompiler.NameOf(compilation.Node.Id), compilation.Node.Id, member);
            compilation.Builder.BindExecutor(answer);
            compilation.Builder.AddEdge<AgentNodeCall>(compilation.Executor, answer, call => call is not null);
            compilation.Builder.AddEdge<AgentNodeReply>(answer, compilation.Executor, reply => reply is not null);
            return new ContainerBinding(compilation.Executor, compilation.Executor);
        }
    }

    private sealed class Answer(string id, string node, Func<string, string, AgentNodeReply> member) : Executor<AgentNodeCall>(id)
    {
        public override ValueTask HandleAsync(AgentNodeCall message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            context.SendMessageAsync(member(node, message.Message), cancellationToken: cancellationToken);

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<AgentNodeReply>();
    }
}

/// <summary>T7.7: a sequential team hands each member the one before's answer.</summary>
[Trait("Category", "Unit")]
public sealed class SequentialTeamTests
{
    [Fact]
    public async Task Each_member_receives_the_one_befores_output()
    {
        var (events, result) = await TeamRig.RunAsync(TeamRig.Golden("team-sequential"), (node, message) => TeamRig.Says($"{node}({message})"));

        TeamRig.Spoke(events, "draft", "review", "polish").Should().Equal("draft", "review", "polish");
        result!.Value.GetProperty("text").GetString().Should().Be("polish(review(draft(Write it)))");
    }
}

/// <summary>T7.7: a concurrent team's members run in one superstep, and each way to combine gives its result.</summary>
[Trait("Category", "Unit")]
public sealed class ConcurrentTeamTests
{
    private static readonly Dictionary<string, string> Votes = new(StringComparer.Ordinal) { ["billing"] = "yes", ["legal"] = "no", ["tech"] = "yes" };

    [Fact]
    public async Task The_members_run_at_the_same_time_and_their_answers_are_merged()
    {
        var (events, result) = await TeamRig.RunAsync(TeamRig.Golden("team-concurrent"), (node, _) => TeamRig.Says(Votes[node]));

        var started = events.OfType<NodeStartedEvent>().Where(e => Votes.ContainsKey(e.NodeId)).Select(e => e.Step).Distinct();
        started.Should().ContainSingle("the members are branches of one Parallel, started together");
        result!.Value.GetProperty("text").GetString().Should().Be("billing: yes\n\nlegal: no\n\ntech: yes");
    }

    [Fact]
    public async Task A_vote_gives_the_answer_most_members_gave()
    {
        var plan = TeamRig.Golden("team-concurrent");
        Rule(plan, "vote");

        var (_, result) = await TeamRig.RunAsync(plan, (node, _) => TeamRig.Says(Votes[node]));

        result!.Value.GetProperty("text").GetString().Should().Be("yes");
    }

    [Fact]
    public async Task With_the_first_rule_the_team_goes_on_once_at_the_first_answer()
    {
        var plan = TeamRig.Golden("team-concurrent");
        Rule(plan, "first");

        var (events, result) = await TeamRig.RunAsync(plan, (node, _) => TeamRig.Says(node + " answered"));

        events.OfType<NodeCompletedEvent>().Count(e => e.NodeId == "combine").Should().Be(1, "the Parallel goes on once, whatever ends after");
        result!.Value.GetProperty("text").GetString().Should().BeOneOf("billing answered", "legal answered", "tech answered");
    }

    [Fact]
    public void The_vote_operation_keeps_the_value_given_most_often_and_the_earliest_of_a_tie()
    {
        static string? Vote(params string[] values) =>
            ListOperationsNodeFactory.Apply("mode", JsonSerializer.SerializeToElement(values), default).SingleOrDefault().GetString();

        Vote("a", "b", "b").Should().Be("b");
        Vote("a", "b").Should().Be("a");
        ListOperationsNodeFactory.Apply("mode", JsonSerializer.SerializeToElement(Array.Empty<string>()), default).Should().BeEmpty();
    }

    // The plan the compiler writes for the rule: first waits for the first answer; both read the members inside the Parallel.
    private static void Rule(JsonObject plan, string rule)
    {
        var graph = plan["graph"]!.AsObject();
        var nodes = graph["nodes"]!.AsArray();
        var combine = TeamRig.Node(plan, "combine");
        var sources = new JsonArray(Votes.Keys.Order(StringComparer.Ordinal).Select(m => (JsonNode)JsonValue.Create($"{{{{{m}.text}}}}")).ToArray());
        if (rule == "first")
        {
            TeamRig.Node(plan, "members")["config"]!["waitFor"] = "first";
            combine["type"] = "variable-aggregator";
            combine["config"] = new JsonObject { ["sources"] = sources };
            nodes.Add(new JsonObject { ["id"] = "result", ["type"] = "message", ["typeVersion"] = "1", ["config"] = new JsonObject { ["text"] = "{{combine.value}}" }, ["references"] = new JsonArray() });
        }
        else
        {
            combine["type"] = "list-operations";
            combine["config"] = new JsonObject { ["operation"] = "mode", ["items"] = sources };
            nodes.Add(new JsonObject { ["id"] = "result", ["type"] = "message", ["typeVersion"] = "1", ["config"] = new JsonObject { ["text"] = "{{combine.first}}" }, ["references"] = new JsonArray() });
        }

        graph["edges"]!.AsArray().Add(new JsonObject { ["from"] = "combine", ["to"] = "result" });
    }
}

/// <summary>T7.7: a group team's manager chooses the speakers, by rule or as an agent, and the conversation ends on <c>done</c> or at its
/// turns.</summary>
[Trait("Category", "Unit")]
public sealed class GroupTeamTests
{
    [Fact]
    public async Task Round_robin_gives_each_member_a_turn_in_order_up_to_the_teams_turns()
    {
        var turn = 0;
        var (events, result) = await TeamRig.RunAsync(TeamRig.Golden("team-group"), (node, _) => TeamRig.Says($"{node} {++turn}"));

        TeamRig.Spoke(events, "author", "critic").Should().Equal("author", "critic", "author", "critic", "author", "critic", "author", "critic");
        result!.Value.GetProperty("text").GetString().Should().Be("critic 8", "the result is the last word of the transcript");
    }

    [Fact]
    public async Task A_manager_agent_names_each_speaker_and_ends_the_conversation_when_it_says_done()
    {
        var plan = TeamRig.Golden("team-group");
        var next = TeamRig.Node(plan, "next");
        next["type"] = "agent";
        next["config"] = new JsonObject { ["agent"] = "support--chair", ["agentVersion"] = "v1", ["prompt"] = "{{conv.transcript | json}}" };
        foreach (var rule in TeamRig.Node(plan, "speaker")["config"]!["cases"]!.AsArray())
        {
            rule!["rule"]!["left"] = "{{next.structured.speaker}}";
        }

        TeamRig.Node(plan, "turns")["config"]!["until"]!["any"]![0]!["left"] = "{{next.structured.done}}";
        var chosen = new[] { "critic", "critic", "author" };
        var asked = 0;

        var (events, result) = await TeamRig.RunAsync(plan, (node, message) => node == "next"
            ? TeamRig.Says("chair", structured: JsonSerializer.SerializeToElement(new { speaker = chosen[asked], done = ++asked == chosen.Length }))
            : TeamRig.Says($"{node} saw {JsonSerializer.Deserialize<string[]>(message)!.Length}"));

        TeamRig.Spoke(events, "author", "critic").Should().Equal("critic", "critic", "author");
        result!.Value.GetProperty("text").GetString().Should().Be("author saw 3", "each member reads the transcript so far, the task and the turns before");
    }
}

/// <summary>T7.7: a team's limits are its flow's, and hold for the whole tree whichever member spends the last token.</summary>
[Trait("Category", "Unit")]
public sealed class TeamLimitTests
{
    [Theory]
    [InlineData(25, "polish")]
    [InlineData(15, "review")]
    public async Task A_team_that_reaches_its_token_limit_ends_with_the_reason(int tokens, string last)
    {
        var plan = TeamRig.Golden("team-sequential");
        plan["limits"]!["maxTokens"] = tokens;

        var (events, result) = await TeamRig.RunAsync(plan, (node, _) => TeamRig.Says(node));

        var failed = events.OfType<NodeFailedEvent>().Should().ContainSingle(e => e.Code == RunLimits.TokenLimitCode).Subject;
        failed.NodeId.Should().Be(last, "the member that went past the team's limit ends the run");
        result.Should().BeNull();
    }
}

/// <summary>T7.7: a team's run names each member in order, with what it spent.</summary>
[Trait("Category", "Unit")]
public sealed class TeamTraceTests
{
    [Fact]
    public async Task The_events_name_each_member_in_order_with_its_cost()
    {
        var spend = new Dictionary<string, long>(StringComparer.Ordinal) { ["draft"] = 10, ["review"] = 4, ["polish"] = 6 };

        var (events, _) = await TeamRig.RunAsync(TeamRig.Golden("team-sequential"), (node, _) => TeamRig.Says(node, spend[node]));

        var members = events.OfType<NodeCompletedEvent>().Where(e => spend.ContainsKey(e.NodeId)).ToList();
        members.Select(e => (e.NodeId, e.Usage!.TotalTokens, e.Usage.Cost)).Should().Equal(("draft", 10L, 0.01m), ("review", 4L, 0.01m), ("polish", 6L, 0.01m));
    }
}
