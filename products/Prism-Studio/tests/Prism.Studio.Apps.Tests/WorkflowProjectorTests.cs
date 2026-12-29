using System.Text.Json;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Tests;

/// <summary>Instances of Prism AI Workflow as their events, as the run plane reads them: one table for each kind of flow (T7.6).</summary>
internal static class Flows
{
    private static readonly RunId Run = new("run_f");

    [ThreadStatic]
    private static long _sequence;

    private static ComponentEvent E(string type, object payload) =>
        new(++_sequence, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(payload)) { Run = Run };

    private static ComponentEvent Custom(string type, object properties) => E("custom." + type, new { eventType = type, properties });

    private static ComponentEvent Started(bool resumed = false) => E("workflow.started", new { workflow = "support--flow", version = "1.0.0", attempt = 1, resumed });

    private static ComponentEvent Node(string id, string port = "default", long? input = null) =>
        Custom("node-completed", new { NodeId = id, Port = port, Duration = "00:00:00.0420000", Usage = input is null ? null : new { InputTokens = input, OutputTokens = 2, TotalTokens = input + 2, Cost = 0.01m } });

    private static ComponentEvent Begun(string id, int step) => Custom("node-started", new { NodeId = id, Step = step });

    private static ComponentEvent Update(string text, string executor = "message:say") => E("agent.update", new { executorId = executor, text });

    private static ComponentEvent Output(string text) => E("workflow.output", new { executorId = "flow:result", result = JsonSerializer.Serialize(new { node = "say", text, output = new { text } }) });

    private static ComponentEvent Terminated(string status, string? reason = null) => E("workflow.terminated", new { status, reason });

    public static IReadOnlyDictionary<string, ComponentEvent[]> Tables()
    {
        _sequence = 0;
        var straight = new[]
        {
            Started(), Begun("begin", 1), Node("begin"), E("superstep.completed", new { }), Begun("say", 2), Update("Hello "), Update("Dana."), Node("say"), Output("Hello Dana."),
            Terminated("Completed"),
        };
        var branch = new[] { Started(), Begun("sort", 1), Node("sort", "billing", input: 10), Begun("money", 2), Node("money"), Output("Billed."), Terminated("Completed") };
        var loop = new[] { Started(), Begun("again", 1), Node("again", "loop"), Begun("again", 2), Node("again", "loop"), Begun("again", 3), Node("again"), Output("Done."), Terminated("Completed") };
        var agent = new[]
        {
            Started(), Begun("ask", 1), E("request.pending", new { requestId = "r1", portId = "agent.ask/run", data = new { node = "agent.ask", run = "wf-abc", ordinal = 0 } }),
            E("workflow.waiting", new { status = "AwaitingInput", reason = "request" }), E("request.answered", new { requestId = "r1", portId = "agent.ask/run", actor = "prism-agents" }),
            Started(resumed: true), Node("ask", input: 30), Output("The claim is valid."), Terminated("Completed"),
        };
        var approval = new[]
        {
            Started(), Begun("ok", 1),
            E("approval.requested", new { approvalId = "a1", executorId = "approval:ok:decision", reason = "The flow's approval step 'ok'.", assignees = new[] { "dana" }, expiresAt = "2026-12-28T00:00:00Z" }),
            E("workflow.waiting", new { status = "AwaitingApproval", reason = "approval" }),
            E("approval.decided", new { approvalId = "a1", executorId = "approval:ok:decision", outcome = "Approve", deciderId = "dana", state = "Approved" }),
            Started(resumed: true), Node("ok", "approved"), Output("approved by dana"), Terminated("Completed"),
        };
        var question = new[]
        {
            Started(), Begun("ask", 1), Update("Let me ask. ", "message:intro"),
            E("request.pending", new { requestId = "q1", portId = "input:ask", data = new { kind = "input", nodeId = "ask", data = new { prompt = "Which order?", schema = new { type = "object" } } } }),
            E("workflow.waiting", new { status = "AwaitingInput", reason = "request" }), Custom("conversation-variable-set", new { Key = "order", Value = "A-7" }),
            E("request.answered", new { requestId = "q1", portId = "input:ask", actor = "dana" }), Started(resumed: true), Node("ask"), Output("Order A-7."), Terminated("Completed"),
        };
        var handled = new[]
        {
            Started(), Begun("call", 1), Custom("node-failed", new { NodeId = "call", Code = "node.failed", Message = "boom", Handled = true }), Node("call", "error"),
            Custom("node-attachment", new { NodeId = "doc", Name = "report.md", MediaType = "text/markdown", BlobKey = "files/k/report.md", SizeBytes = 12 }), Output("Recovered."),
            Terminated("Completed"),
        };
        var failure = new[] { Started(), Begun("call", 1), Custom("node-failed", new { NodeId = "call", Code = "subflow.failed", Message = "boom" }), Terminated("DeadStopped", "boom") };
        var cancelled = new[] { Started(), E("instance.suspended", new { reason = "pause" }), E("instance.resumed", new { reason = "go" }), Terminated("Cancelled", "The user left.") };
        var answered = new[]
        {
            Started(), Begun("reply", 1), Update("Annual leave is ", "answer:reply"), Update("twenty-five days.", "answer:reply"),
            Custom("node-citations", new { NodeId = "reply", Citations = """[{"start":0,"end":33,"sources":[1]}]""", Sources = """[{"id":1,"documentName":"Handbook.pdf","binding":"main"}]""" }),
            Node("reply"), Output("Annual leave is twenty-five days."), Terminated("Completed"),
        };
        return new Dictionary<string, ComponentEvent[]>
        {
            ["straight"] = straight,
            ["branch"] = branch,
            ["loop"] = loop,
            ["agent"] = agent,
            ["approval"] = approval,
            ["question"] = question,
            ["handled"] = handled,
            ["failure"] = failure,
            ["cancelled"] = cancelled,
            ["answered"] = answered,
        };
    }

    public static async Task<List<StudioEvent>> ProjectAsync(IEnumerable<ComponentEvent> events, ProjectionContext? context = null)
    {
        var result = new List<StudioEvent>();
        await foreach (var item in new WorkflowEventProjector().Project(events.ToAsyncEnumerable(), context ?? new ProjectionContext(), CancellationToken.None))
        {
            result.Add(item);
        }

        return result;
    }
}

/// <summary>T7.6: tables of an instance's events and the Studio events they give (L07, section 4.2), for each kind of flow.</summary>
public sealed class WorkflowProjectorTests
{
    private static async Task<IReadOnlyList<string>> TypesAsync(string table, ProjectionContext? context = null) =>
        [.. (await Flows.ProjectAsync(Flows.Tables()[table], context)).Select(e => e.Type)];

    [Fact]
    public async Task A_straight_flow_streams_its_text_and_ends_with_usage_the_message_and_its_completion()
    {
        var events = await Flows.ProjectAsync(Flows.Tables()["straight"]);

        events.Select(e => e.Type).Should().Equal("run.started", "node.started", "node.completed", "node.started", "content.delta", "content.delta", "node.completed", "usage",
            "message.completed", "run.completed");
        events.Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().Be("Hello Dana.");
        events.Where(e => e.Type == "content.delta").Should().OnlyContain(e => !e.IsTransient && e.Data.GetProperty("nodeId").GetString() == "say",
            "the instance stored its agents' updates, so each has an identifier");
        var completed = events.First(e => e.Type == "node.completed").Data;
        (completed.GetProperty("nodeId").GetString(), completed.GetProperty("port").GetString(), completed.GetProperty("durationMs").GetInt64()).Should().Be(("begin", "default", 42));
    }

    [Fact]
    public async Task A_branch_a_loop_and_a_handled_failure_show_their_ports_and_the_usage_adds_up()
    {
        var branch = await Flows.ProjectAsync(Flows.Tables()["branch"]);
        branch.First(e => e.Type == "node.completed").Data.GetProperty("port").GetString().Should().Be("billing");
        branch.Single(e => e.Type == "usage").Data.GetProperty("usage").GetProperty("inputTokens").GetInt64().Should().Be(10);
        branch.Single(e => e.Type == "usage").Data.GetProperty("cost").GetDecimal().Should().Be(0.01m);
        (await TypesAsync("loop")).Count(t => t == "node.completed").Should().Be(3);

        var handled = await Flows.ProjectAsync(Flows.Tables()["handled"]);
        handled.Select(e => e.Type).Should().ContainInOrder("node.failed", "node.completed", "attachment", "run.completed");
        handled.Single(e => e.Type == "node.failed").Data.GetProperty("handled").GetBoolean().Should().BeTrue();
        handled.Single(e => e.Type == "attachment").Data.GetProperty("name").GetString().Should().Be("report.md");
    }

    [Fact]
    public async Task An_agent_node_names_its_child_run_and_the_wait_is_a_suspension()
    {
        var events = await Flows.ProjectAsync(Flows.Tables()["agent"]);

        events.Select(e => e.Type).Should().ContainInOrder("run.started", "node.started", "agent.delegated", "run.suspended", "run.resumed", "node.completed", "agent.returned", "run.completed");
        var delegated = events.Single(e => e.Type == "agent.delegated").Data;
        (delegated.GetProperty("nodeId").GetString(), delegated.GetProperty("childRunId").GetString()).Should().Be(("ask", "wf-abc"));

        // T7.7: the member's return names its run and what it spent, so a team's run shows who did what at what cost.
        var returned = events.Single(e => e.Type == "agent.returned").Data;
        (returned.GetProperty("nodeId").GetString(), returned.GetProperty("childRunId").GetString(), returned.GetProperty("status").GetString()).Should().Be(("ask", "wf-abc", "Completed"));
        (returned.GetProperty("usage").GetProperty("inputTokens").GetInt64(), returned.GetProperty("cost").GetDecimal()).Should().Be((30L, 0.01m));
        events.Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().Be("The claim is valid.");
    }

    [Fact]
    public async Task An_approval_step_is_requested_and_decided_with_its_node()
    {
        var events = await Flows.ProjectAsync(Flows.Tables()["approval"]);

        var requested = events.Single(e => e.Type == "approval.requested").Data;
        (requested.GetProperty("requestId").GetString(), requested.GetProperty("nodeId").GetString()).Should().Be(("a1", "ok"));
        requested.GetProperty("assignees")[0].GetString().Should().Be("dana");
        var decided = events.Single(e => e.Type == "approval.decided").Data;
        (decided.GetProperty("decision").GetString(), decided.GetProperty("decidedBy").GetString()).Should().Be(("approved", "dana"));
    }

    [Fact]
    public async Task A_question_shows_the_text_so_far_when_the_flow_parks_and_its_variables_reach_the_follower_alone()
    {
        var client = await Flows.ProjectAsync(Flows.Tables()["question"]);
        var follower = await Flows.ProjectAsync(Flows.Tables()["question"], new ProjectionContext { IncludeInternal = true });

        client.Select(e => e.Type).Should().ContainInOrder("input.requested", "run.suspended", "message.completed", "input.received", "run.resumed", "run.completed");
        var asked = client.Single(e => e.Type == "input.requested").Data;
        (asked.GetProperty("nodeId").GetString(), asked.GetProperty("question").GetString()).Should().Be(("ask", "Which order?"));
        client.First(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().Be("Let me ask. ");
        client.Should().NotContain(e => e.Type == WorkflowEventProjector.VariablesEvent);
        follower.Single(e => e.Type == WorkflowEventProjector.VariablesEvent).Data.GetProperty("variables").GetProperty("order").GetString().Should().Be("A-7");
    }

    [Fact]
    public async Task A_failure_and_a_cancellation_end_the_run_as_they_ended()
    {
        var failed = await Flows.ProjectAsync(Flows.Tables()["failure"]);
        failed.Select(e => e.Type).Should().Equal("run.started", "node.started", "node.failed", "run.failed");
        failed.Last().Data.GetProperty("message").GetString().Should().Be("boom");
        (await TypesAsync("cancelled")).Should().Equal("run.started", "run.suspended", "run.resumed", "run.cancelled");
    }

    [Fact]
    public async Task An_answer_nodes_citations_come_before_the_message_and_are_hidden_from_a_caller_without_content()
    {
        var events = await Flows.ProjectAsync(Flows.Tables()["answered"]);
        var hidden = await Flows.ProjectAsync(Flows.Tables()["answered"], new ProjectionContext { CanReadContent = false });

        events.Select(e => e.Type).Should().ContainInConsecutiveOrder("usage", "citations", "message.completed", "run.completed");
        var cited = events.Single(e => e.Type == "citations").Data;
        cited.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
        cited.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Handbook.pdf");
        var message = events.Single(e => e.Type == "message.completed").Data;
        (message.GetProperty("text").GetString(), message.GetProperty("citations").GetProperty("sources")[0].GetProperty("binding").GetString())
            .Should().Be(("Annual leave is twenty-five days.", "main"));
        hidden.Should().NotContain(e => e.Type == "citations");
        hidden.Single(e => e.Type == "message.completed").Data.TryGetProperty("citations", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_caller_without_content_sees_no_text_question_or_reason()
    {
        var hidden = new ProjectionContext { CanReadContent = false };

        var straight = await Flows.ProjectAsync(Flows.Tables()["straight"], hidden);
        var question = await Flows.ProjectAsync(Flows.Tables()["question"], hidden);
        var failure = await Flows.ProjectAsync(Flows.Tables()["failure"], hidden);

        straight.Should().NotContain(e => e.Type == "content.delta");
        straight.Single(e => e.Type == "message.completed").Data.TryGetProperty("text", out _).Should().BeFalse();
        question.Single(e => e.Type == "input.requested").Data.TryGetProperty("question", out _).Should().BeFalse();
        failure.Last().Data.TryGetProperty("message", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("approval:ok:decision", "ok")]
    [InlineData("tool:act:decision", "act")]
    [InlineData("agent.ask/run", "ask")]
    [InlineData("agent.ask", "ask")]
    [InlineData("input:ask", "ask")]
    [InlineData("plain", "plain")]
    [InlineData(null, null)]
    public void An_executor_or_a_port_names_its_node(string? executor, string? node) => WorkflowEventProjector.NodeOf(executor).Should().Be(node);
}

/// <summary>T7.6: a stream of a flow resumed after any of its events continues exactly, as an agent's does.</summary>
public sealed class WorkflowProjectorResumeTests
{
    public static TheoryData<string> Tables() => [.. Flows.Tables().Keys];

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task Every_cut_point_continues_exactly(string table)
    {
        var events = Flows.Tables()[table];
        var full = (await Flows.ProjectAsync(events)).Where(e => !e.IsTransient).ToList();
        full.Select(e => e.Id).Should().OnlyHaveUniqueItems();
        for (var cut = 0; cut < full.Count; cut++)
        {
            var resumed = (await Flows.ProjectAsync(events, new ProjectionContext { LastEventId = full[cut].Id })).Where(e => !e.IsTransient).ToList();
            resumed.Select(e => e.Id).Should().Equal(full.Skip(cut + 1).Select(e => e.Id), $"after {full[cut].Id} of {table}");
            resumed.Select(e => e.Type).Should().Equal(full.Skip(cut + 1).Select(e => e.Type));
        }
    }

    [Fact]
    public async Task A_reconnection_after_a_stored_update_continues_after_it_and_one_amid_unstored_updates_gets_the_text_so_far()
    {
        var events = Flows.Tables()["straight"];
        var firstDelta = (await Flows.ProjectAsync(events)).First(e => e.Type == "content.delta").Id;
        var resumed = await Flows.ProjectAsync(events, new ProjectionContext { LastEventId = firstDelta });
        resumed.First().Type.Should().Be("content.delta");
        resumed.First().Data.GetProperty("text").GetString().Should().Be("Dana.");

        ComponentEvent E(long? sequence, string type, object payload) => new(sequence, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(payload));
        ComponentEvent[] unstored =
        [
            E(1, "workflow.started", new { resumed = false }), E(2, "custom.node-started", new { properties = new { NodeId = "say", Step = 1 } }),
            E(null, "agent.update", new { executorId = "message:say", text = "Let me check. " }), E(3, "superstep.completed", new { }),
            E(4, "custom.node-completed", new { properties = new { NodeId = "say", Port = "default" } }),
        ];
        var amid = await Flows.ProjectAsync(unstored, new ProjectionContext { LastEventId = "3.0" });
        amid.First().Type.Should().Be("message.snapshot");
        amid.First().Data.GetProperty("text").GetString().Should().Be("Let me check. ");
        (await Flows.ProjectAsync(unstored)).Count(e => e.Type == "content.delta" && e.IsTransient).Should().Be(1);
    }
}
