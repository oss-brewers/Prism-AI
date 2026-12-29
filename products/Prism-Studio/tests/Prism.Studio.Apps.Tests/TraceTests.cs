using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Tracing;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Testing;

namespace Prism.Studio.Apps.Tests;

/// <summary>Recorded runs, as the components write their events and records: an agent with its tools, passages and a guardrail; an agent that
/// delegates; an agent refused by policy; a flow with a branch, a retry, a handled failure and an agent node; a flow that fails; and a team of each
/// pattern, whose members are agent nodes with child runs.</summary>
internal static class Recorded
{
    public static readonly DateTimeOffset At = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static ComponentEvent E(long sequence, string type, object payload, double seconds = 0, string? run = null) =>
        new(sequence, type, At.AddSeconds(seconds + sequence), JsonSerializer.SerializeToElement(payload, Json)) { Run = run is null ? null : new RunId(run) };

    private static object Usage(long input, long output, decimal? cost) => new { inputTokens = input, outputTokens = output, cost, currency = cost is null ? null : "USD" };

    // An agent's run of one step that answers with a model call: what each member of a team does.
    public static AgentRunMaterial Member(string run, string agent, long tokens, decimal cost, string answer = "done") => new(new RunId(run),
    [
        E(1, "run.started", new { agent, agentVersion = "1", session = "ses_" + run }, run: run),
        E(2, "step.started", new { agent, step = 1 }, run: run),
        E(3, "model.completed", new { agent, step = 1, model = "openai/gpt-5-mini", usage = Usage(tokens, tokens / 4, cost), latency = "00:00:00.5000000", attempts = 1 }, run: run),
        E(4, "step.completed", new { agent, step = 1, usage = Usage(tokens, tokens / 4, cost) }, run: run),
        E(5, "run.completed", new { agent, status = "completed", reason = "completed", usage = Usage(tokens, tokens / 4, null), cost, currency = "USD" }, run: run),
    ], new AgentRunRecord(new RunId(run), agent, "Completed")
    {
        AgentVersion = "1",
        InputTokens = tokens,
        OutputTokens = tokens / 4,
        Cost = cost,
        Currency = "USD",
        StartedAt = At,
        FinishedAt = At.AddSeconds(5),
    });

    public static AgentRunMaterial Agent() => new(new RunId("run_agent"),
    [
        E(1, "run.started", new { agent = "triage", agentVersion = "3", session = "ses_1" }),
        E(2, "step.started", new { agent = "triage", step = 1 }),
        E(3, "model.completed", new { agent = "triage", step = 1, model = "openai/gpt-5", usage = Usage(900, 40, 0.0021m), latency = "00:00:00.8000000", attempts = 2, finishReason = "tool_calls" }),
        E(4, "tool.started", new { agent = "triage", step = 1, callId = "call_1", tool = "lookup_order", risk = "readOnly", argumentsSha256 = new string('a', 64), attempt = 1 }),
        E(5, "tool.completed", new { agent = "triage", step = 1, callId = "call_1", tool = "lookup_order", outcome = "succeeded", duration = "00:00:00.2500000" }),
        E(6, "guardrail.verdict", new { agent = "triage", step = 1, guardrail = "pii", stage = "toolCall", verdict = "changed", reason = "an address was masked", callId = "call_1" }),
        E(7, "step.completed", new { agent = "triage", step = 1, usage = Usage(900, 40, 0.0021m) }),
        E(8, "step.started", new { agent = "triage", step = 2 }),
        E(9, "model.completed", new { agent = "triage", step = 2, model = "openai/gpt-5", usage = Usage(900, 80, 0.0021m), latency = "00:00:01.2000000", attempts = 1, finishReason = "stop" }),
        E(10, "step.completed", new { agent = "triage", step = 2, usage = Usage(900, 80, 0.0021m) }),
        E(11, "run.completed", new { agent = "triage", status = "completed", reason = "completed", usage = Usage(1800, 120, null), cost = 0.0042m, currency = "USD" }),
    ], new AgentRunRecord(new RunId("run_agent"), "triage", "Completed")
    {
        AgentVersion = "3",
        ToolCalls = [new AgentToolCallRecord(1, "call_1", "lookup_order")
        {
            Arguments = JsonElement.Parse("""{"orderId":"A-1009"}"""), Result = JsonElement.Parse("""{"status":"refunded","on":"2026-12-12"}"""), State = "Completed", Attempts = 1,
        }],
        Sources =
        [
            new AgentSourceRecord(1, "doc-1") { DocumentName = "Refunds 2026.pdf", Pages = [3], Score = 0.82, Step = 2, Origin = "knowledge", Dataset = "policies" },
            new AgentSourceRecord(2, "doc-2") { DocumentName = "Orders FAQ.md", Score = 0.61, Step = 2, Origin = "knowledge", Dataset = "policies" },
        ],
        InputTokens = 1800,
        OutputTokens = 120,
        Cost = 0.0042m,
        Currency = "USD",
        StartedAt = At,
        FinishedAt = At.AddSeconds(11),
        TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
    });

    // An agent that delegates to a researcher (Prism-Agents' own delegation): the child run's steps beneath the parent's.
    public static AgentRunMaterial Delegating() => new(new RunId("run_lead"),
    [
        E(1, "run.started", new { agent = "lead", agentVersion = "2", session = "ses_2" }),
        E(2, "step.started", new { agent = "lead", step = 1 }),
        E(3, "model.completed", new { agent = "lead", step = 1, model = "openai/gpt-5", usage = Usage(400, 30, 0.001m), latency = "00:00:00.4000000", attempts = 1 }),
        E(4, "delegation.started", new { agent = "lead", step = 1, callId = "call_d", childRun = "run_research", childAgent = "researcher" }),
        E(5, "delegation.completed", new { agent = "lead", step = 1, callId = "call_d", childRun = "run_research", childAgent = "researcher", status = "completed", reason = "completed" }),
        E(6, "step.completed", new { agent = "lead", step = 1, usage = Usage(400, 30, 0.001m) }),
        E(7, "run.completed", new { agent = "lead", status = "completed", reason = "completed", usage = Usage(400, 30, null), cost = 0.001m, currency = "USD" }),
    ], new AgentRunRecord(new RunId("run_lead"), "lead", "Completed") { AgentVersion = "2", InputTokens = 400, OutputTokens = 30, Cost = 0.001m, Currency = "USD", StartedAt = At, FinishedAt = At.AddSeconds(7) })
    {
        Children = new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal) { ["run_research"] = Member("run_research", "researcher", 600, 0.0015m) },
    };

    // An agent whose tool the workspace's policy refused.
    public static AgentRunMaterial Refused() => new(new RunId("run_refused"),
    [
        E(1, "run.started", new { agent = "payouts", agentVersion = "1", session = "ses_3" }),
        E(2, "step.started", new { agent = "payouts", step = 1 }),
        E(3, "tool.started", new { agent = "payouts", step = 1, callId = "call_9", tool = "issue_refund", risk = "destructive", argumentsSha256 = new string('b', 64), attempt = 1 }),
        E(4, "tool.completed", new { agent = "payouts", step = 1, callId = "call_9", tool = "issue_refund", outcome = "denied", errorCode = "tool.denied_by_policy" }),
        E(5, "run.failed", new
        {
            agent = "payouts", status = "failed", reason = "error",
            error = new { code = "tool.denied_by_policy", kind = "forbidden", message = "The tool issue_refund is above the workspace's highest risk.", retryable = false,
                          metadata = new { rule = "tools.maxRisk", setting = "workspace" } },
            usage = Usage(0, 0, null),
        }),
    ], null);

    private static object Node(string node, long step) => new { properties = new { NodeId = node, Step = step } };

    private static object Done(string node, string port, double ms, object? usage = null, int retries = 0, string? inputs = null, string? outputs = null, bool dryRun = false) =>
        new { properties = new { NodeId = node, Port = port, Duration = TimeSpan.FromMilliseconds(ms).ToString("c", System.Globalization.CultureInfo.InvariantCulture), Usage = usage, Retries = retries, Inputs = inputs, Outputs = outputs, DryRun = dryRun } };

    private static object NodeUsage(long input, long output, decimal? cost) => new { InputTokens = input, OutputTokens = output, TotalTokens = input + output, Cost = cost };

    private static object Delegate(string node, string run) => new { portId = $"agent.{node}/run", requestId = "req_" + run, data = new { run } };

    public static (IReadOnlyList<ComponentEvent> Events, IReadOnlyDictionary<string, AgentRunMaterial> Children) Flow()
    {
        var events = new List<ComponentEvent>
        {
            E(1, "workflow.started", new { version = "8", context = new { query = "Where is my refund?" } }),
            E(2, "custom.node-started", Node("begin", 1)),
            E(3, "custom.node-completed", Done("begin", "default", 10, inputs: """{"query":"Where is my refund?"}""", outputs: """{"query":"Where is my refund?"}""")),
            E(4, "custom.node-started", Node("classify", 2)),
            E(5, "custom.node-completed", Done("classify", "refund", 640, NodeUsage(300, 10, 0.0006m), retries: 1, outputs: """{"category":"refund"}""")),
            E(6, "custom.node-started", Node("lookup", 3)),
            E(7, "custom.node-failed", new { properties = new { NodeId = "lookup", Code = "node.transient", Message = "The order service did not answer in 5 seconds.", Duration = "00:00:05", Handled = true } }),
            E(8, "custom.node-completed", Done("lookup", "error", 5000)),
            E(9, "custom.node-started", Node("answer", 4)),
            E(10, "request.pending", Delegate("answer", "run_answer")),
            E(11, "custom.node-completed", Done("answer", "default", 2100, NodeUsage(1200, 90, 0.003m), outputs: "Your refund was issued on 12 December.")),
            E(12, "workflow.output", new { result = """{"text":"Your refund was issued on 12 December."}""" }),
            E(13, "workflow.terminated", new { status = "Completed" }),
        };
        return (events, new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal) { ["run_answer"] = Member("run_answer", "answer", 1200, 0.003m) });
    }

    public static IReadOnlyList<ComponentEvent> FailedFlow() =>
    [
        E(1, "workflow.started", new { version = "8", context = new { query = "Refund A-1009" } }),
        E(2, "custom.node-started", Node("begin", 1)),
        E(3, "custom.node-completed", Done("begin", "default", 5)),
        E(4, "custom.node-started", Node("refund", 2)),
        E(5, "custom.node-failed", new { properties = new { NodeId = "refund", Code = "node.http_status", Message = "The payments service answered 500.", Duration = "00:00:00.3000000", Handled = false } }),
        E(6, "workflow.terminated", new { status = "Failed", reason = "The node refund failed." }),
    ];

    // A team of a pattern: the flow its compiler made, with each member an agent node whose run is a child run.
    public static (IReadOnlyList<ComponentEvent> Events, IReadOnlyDictionary<string, AgentRunMaterial> Children) Team(string pattern)
    {
        var events = new List<ComponentEvent> { E(1, "workflow.started", new { version = "1" }) };
        var children = new Dictionary<string, AgentRunMaterial>(StringComparer.Ordinal);
        var sequence = 1L;
        var step = 0L;
        void Start(string member) => events.Add(E(++sequence, "custom.node-started", Node(member, ++step)));
        void Run(string member, int turn, long tokens)
        {
            var run = $"run_{member}_{turn}";
            events.Add(E(++sequence, "request.pending", Delegate(member, run)));
            children[run] = Member(run, member, tokens, tokens / 100_000m);
        }

        void Finish(string member, long tokens, string port = "default") =>
            events.Add(E(++sequence, "custom.node-completed", Done(member, port, tokens, NodeUsage(tokens, tokens / 4, tokens / 100_000m))));

        switch (pattern)
        {
            case "sequential":
                foreach (var (member, tokens) in new[] { ("draft", 1000L), ("review", 400L), ("polish", 600L) })
                {
                    Start(member);
                    Run(member, 1, tokens);
                    Finish(member, tokens);
                }

                break;
            case "concurrent":
                // Three members in one superstep, ending in another order, then the join.
                foreach (var member in new[] { "legal", "finance", "support" })
                {
                    Start(member);
                    Run(member, 1, 500);
                }

                Finish("finance", 500);
                Finish("support", 500);
                Finish("legal", 500);
                Start("join");
                events.Add(E(++sequence, "custom.node-completed", Done("join", "default", 1)));
                break;
            case "round-robin":
                for (var turn = 1; turn <= 2; turn++)
                {
                    foreach (var member in new[] { "writer", "critic" })
                    {
                        Start(member);
                        Run(member, turn, 300 * turn);
                        Finish(member, 300 * turn);
                    }
                }

                break;
            case "manager":
                // The manager names a speaker each round, as {speaker, done}, until it says it is done.
                var round = 0;
                foreach (var speaker in new[] { "researcher", "writer", (string?)null })
                {
                    round++;
                    Start("manager");
                    Run("manager", round, 200);
                    Finish("manager", 200, speaker ?? "done");
                    if (speaker is not null)
                    {
                        Start(speaker);
                        Run(speaker, 1, 700);
                        Finish(speaker, 700);
                    }
                }

                break;
        }

        events.Add(E(++sequence, "workflow.terminated", new { status = "Completed" }));
        return (events, children);
    }
}

/// <summary>T11.1: for an agent, a flow and each team pattern, the trace assembled from the components' recorded events and records equals the
/// expectation committed under tests/fixtures/traces (with <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c> they are written again, for review); content is
/// absent for a caller without the permission; a run's model calls come from the gateway's ledger by its tag and its children's; the reader joins
/// an agent node's child run into the flow's trace.</summary>
[Trait("Category", "Unit")]
public sealed class TraceTests
{
    private static readonly string Folder = Source("tests", "fixtures", "traces");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Source(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tests", "fixtures")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory!.FullName, .. parts]);
    }

    public static TheoryData<string> Cases => ["agent", "agent-delegating", "agent-refused", "flow", "flow-failed", "team-sequential", "team-concurrent", "team-round-robin", "team-manager"];

    private static RunTrace Assemble(string name, bool content) => name switch
    {
        "agent" => RunTraceAssembler.Agent("completed", Recorded.Agent(), content),
        "agent-delegating" => RunTraceAssembler.Agent("completed", Recorded.Delegating(), content),
        "agent-refused" => RunTraceAssembler.Agent("failed", Recorded.Refused(), content),
        "flow" => RunTraceAssembler.Flow("completed", "run_flow", Recorded.Flow().Events, Recorded.Flow().Children, content),
        "flow-failed" => RunTraceAssembler.Flow("failed", "run_flow_failed", Recorded.FailedFlow(), new Dictionary<string, AgentRunMaterial>(), content),
        _ => RunTraceAssembler.Flow("completed", "run_" + name, Recorded.Team(name["team-".Length..]).Events, Recorded.Team(name["team-".Length..]).Children, content),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_recorded_run_assembles_into_its_committed_trace(string name)
    {
        var text = JsonSerializer.Serialize(Assemble(name, content: true), Json).ReplaceLineEndings("\n") + "\n";
        var path = Path.Combine(Folder, name + ".trace.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(path, text);
        }

        text.Should().Be(File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Content_is_absent_for_a_caller_without_the_permission(string name)
    {
        var trace = Assemble(name, content: false);
        var text = JsonSerializer.Serialize(trace, Json);

        trace.ContentHidden.Should().BeTrue();
        text.Should().NotContain("\"input\"").And.NotContain("\"output\"").And.NotContain("A-1009").And.NotContain("refunded").And.NotContain("did not answer")
            .And.NotContain("above the workspace").And.NotContain("12 December");
        var full = JsonSerializer.Serialize(Assemble(name, content: true) with { ContentHidden = true }, Json);
        Strip(full).Should().Be(Strip(text), "the same trace, less its content");
    }

    // A trace's text without its content: inputs, outputs and messages.
    private static string Strip(string text)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        void Walk(System.Text.Json.Nodes.JsonNode? n)
        {
            switch (n)
            {
                case System.Text.Json.Nodes.JsonObject o:
                    foreach (var key in new[] { "input", "output", "message" })
                    {
                        o.Remove(key);
                    }

                    foreach (var (_, child) in o.ToList())
                    {
                        Walk(child);
                    }

                    break;
                case System.Text.Json.Nodes.JsonArray a:
                    foreach (var child in a)
                    {
                        Walk(child);
                    }

                    break;
            }
        }

        Walk(node);
        return node.ToJsonString();
    }

    [Fact]
    public void Why_a_run_failed_names_the_node_the_code_whether_a_retry_can_succeed_and_the_rule_that_refused()
    {
        var refused = Assemble("agent-refused", content: true).Failure!;
        refused.Should().BeEquivalentTo(new TraceFailure("tool.denied_by_policy", false)
        {
            NodeId = null,
            Message = "The tool issue_refund is above the workspace's highest risk.",
            Rule = "tools.maxRisk",
            SetIn = "workspace",
        });

        var failed = Assemble("flow-failed", content: true);
        failed.Failure!.NodeId.Should().Be("refund");
        failed.Failure.Code.Should().Be("node.http_status");
        failed.Nodes.Single(n => n.NodeId == "refund").Activations.Single().Status.Should().Be("failed");
        Assemble("flow", content: true).Failure.Should().BeNull("a failure the error policy handled does not fail the run");
    }

    [Fact]
    public void A_flow_that_waits_and_resumes_is_one_trace_with_each_activation_once()
    {
        IReadOnlyList<ComponentEvent> events =
        [
            Recorded.E(1, "workflow.started", new { version = "8" }),
            Recorded.E(2, "custom.node-started", new { properties = new { NodeId = "ask", Step = 1 } }),
            Recorded.E(3, "request.pending", new { portId = "input:ask", requestId = "q1", data = new { data = new { prompt = "Which order?" } } }),
            Recorded.E(4, "workflow.waiting", new { reason = "input" }),
        ];
        var waiting = RunTraceAssembler.Flow("waiting", "run_wait", events, new Dictionary<string, AgentRunMaterial>(), content: true);
        waiting.Nodes.Single().Activations.Single().Status.Should().Be("waiting");

        IReadOnlyList<ComponentEvent> resumed =
        [
            .. events,
            Recorded.E(5, "workflow.started", new { version = "8", resumed = true }, seconds: 3600),
            Recorded.E(6, "request.answered", new { portId = "input:ask", requestId = "q1", actor = "user:ana" }, seconds: 3600),
            Recorded.E(7, "custom.node-completed", new { properties = new { NodeId = "ask", Port = "default", Duration = "01:00:00" } }, seconds: 3600),
            Recorded.E(8, "custom.node-started", new { properties = new { NodeId = "say", Step = 2 } }, seconds: 3600),
            Recorded.E(9, "custom.node-completed", new { properties = new { NodeId = "say", Port = "default", Duration = "00:00:00.0100000" } }, seconds: 3600),
            Recorded.E(10, "workflow.terminated", new { status = "Completed" }, seconds: 3600),
        ];
        var trace = RunTraceAssembler.Flow("completed", "run_wait", resumed, new Dictionary<string, AgentRunMaterial>(), content: true);

        trace.Nodes.Select(n => (n.NodeId, n.Activations.Count, n.Activations[0].Status)).Should().Equal(("ask", 1, "completed"), ("say", 1, "completed"));
        trace.Steps.Select(s => s.Id).Should().Equal("ask#1", "say#1");
        trace.Nodes[0].Activations[0].DurationMs.Should().Be(3_600_000, "the wait is part of the node's one activation");
    }

    [Fact]
    public async Task The_overlay_and_the_stream_mark_each_node_a_dry_run_did_not_execute()
    {
        IReadOnlyList<ComponentEvent> events =
        [
            Recorded.E(1, "workflow.started", new { version = "8", context = new { query = "refund", dryRun = true } }),
            Recorded.E(2, "custom.node-started", new { properties = new { NodeId = "post", Step = 1 } }),
            Recorded.E(3, "custom.node-completed", new { properties = new { NodeId = "post", Port = "default", Duration = "00:00:00", DryRun = true, Outputs = """{"status":201}""" } }),
            Recorded.E(4, "custom.node-started", new { properties = new { NodeId = "say", Step = 2 } }),
            Recorded.E(5, "custom.node-completed", new { properties = new { NodeId = "say", Port = "default", Duration = "00:00:00.0010000", DryRun = false } }),
            Recorded.E(6, "workflow.terminated", new { status = "Completed" }),
        ];

        var trace = RunTraceAssembler.Flow("completed", "run_dry", events, new Dictionary<string, AgentRunMaterial>(), content: true);

        trace.DryRun.Should().BeTrue();
        trace.Nodes.Single(n => n.NodeId == "post").Activations.Single().DryRun.Should().BeTrue();
        trace.Nodes.Single(n => n.NodeId == "say").Activations.Single().DryRun.Should().BeNull();

        var projected = new List<StudioEvent>();
        await foreach (var item in new Projection.WorkflowEventProjector().Project(Stream(events), new Projection.ProjectionContext(), Ct))
        {
            projected.Add(item);
        }

        var completed = projected.Where(e => e.Type == "node.completed").ToDictionary(e => e.Data.GetProperty("nodeId").GetString()!, e => e.Data);
        completed["post"].GetProperty("dryRun").GetBoolean().Should().BeTrue();
        completed["post"].GetProperty("output").GetProperty("status").GetInt32().Should().Be(201);
        completed["say"].TryGetProperty("dryRun", out _).Should().BeFalse();

        static async IAsyncEnumerable<ComponentEvent> Stream(IReadOnlyList<ComponentEvent> items)
        {
            foreach (var item in items)
            {
                await Task.Yield();
                yield return item;
            }
        }
    }

    [Fact]
    public async Task The_reader_joins_an_agent_nodes_child_run_and_takes_the_runs_model_calls_from_the_ledger()
    {
        var acme = new WorkspaceId("acme");
        var (events, children) = Recorded.Flow();
        var agents = new FakeAgentPlane();
        var child = children["run_answer"];
        agents.Recorded(acme, child.Record!, child.Events);
        var runs = new FakeRunPlane().AddWorkflow(new FakeWorkflow("support--intake", "8")
        {
            Events = [.. events.Where(e => e.Type is not ("workflow.started" or "workflow.output" or "workflow.terminated")).Select(e => (e.Type, (object)e.Payload))],
        });
        var builder = new Principal(acme, "user:ana", PrincipalKind.User).WithPermissions(["runs.read", "runs.read_content", "runs.start"]);
        var started = await runs.StartAsync(builder, new FlowRunStart("support--intake", "8", new RunId("run_flow")), Ct);
        var models = new FakeModelPlane()
            .RecordUsage(acme, new UsageRecordView("u1", "Chat", "openai", "gpt-5-mini") { InputTokens = 300, OutputTokens = 10, Cost = 0.0006m, Currency = "USD", RunId = "run_flow", OccurredAt = DateTimeOffset.UtcNow, Feature = "studio.flow.model" })
            .RecordUsage(acme, new UsageRecordView("u2", "Chat", "openai", "gpt-5-mini") { InputTokens = 1200, OutputTokens = 90, Cost = null, RunId = "run_answer", OccurredAt = DateTimeOffset.UtcNow.AddSeconds(1), Feature = "agents.run" })
            .RecordUsage(acme, new UsageRecordView("u3", "Chat", "openai", "gpt-5-mini") { InputTokens = 5, OutputTokens = 5, Cost = 1m, RunId = "run_other", OccurredAt = DateTimeOffset.UtcNow });
        var link = new RunLink(new RunId("run_flow"), acme, RunComponent.Workflow, started.InstanceId)
        {
            Design = Guid.CreateVersion7(),
            Artefact = new ArtefactRef(ArtefactKind.Workflow, "support--intake", "8"),
            StartedByKind = "user",
            StartedBy = "user:ana",
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        };

        var trace = await new RunTraces(agents, runs, models, new RunTraceOptions { TraceLink = "https://traces.example/{traceId}" }).ReadAsync(builder, link, "completed", content: true, Ct);

        var answer = trace.Steps.Single(s => s.NodeId == "answer");
        answer.Steps.Should().ContainSingle().Which.RunId.Should().Be("run_answer");
        answer.Steps![0].Steps.Should().NotBeEmpty("the child run's steps, read from Prism-Agents, are under its node");
        trace.ModelCalls!.Select(c => c.Id).Should().Equal("u1", "u2");
        trace.Usage!.InputTokens.Should().Be(1500);
        trace.Usage.Cost.Should().BeNull("a call without a price makes the total unknown, never a smaller number");
        trace.TelemetryLink.Should().BeNull("a flow's run records no trace context to link to");
    }

    [Fact]
    public async Task An_agents_trace_links_to_the_telemetry_back_end_and_a_run_the_component_lost_is_what_the_link_holds()
    {
        var acme = new WorkspaceId("acme");
        var agents = new FakeAgentPlane();
        var material = Recorded.Agent();
        agents.Recorded(acme, material.Record!, material.Events);
        var builder = new Principal(acme, "user:ana", PrincipalKind.User).WithPermissions(["runs.read", "runs.read_content"]);
        RunLink LinkOf(string run) => new(new RunId(run), acme, RunComponent.Agents, run)
        {
            Design = Guid.CreateVersion7(),
            Artefact = new ArtefactRef(ArtefactKind.Agent, "support--triage", "3"),
            StartedByKind = "user",
            StartedBy = "user:ana",
            StartedAt = Recorded.At,
        };
        var traces = new RunTraces(agents, options: new RunTraceOptions { TraceLink = "https://traces.example/trace/{traceId}" });

        var trace = await traces.ReadAsync(builder, LinkOf("run_agent"), "completed", content: true, Ct);
        trace.TraceId.Should().Be("4bf92f3577b34da6a3ce929d0e0e4736");
        trace.TelemetryLink.Should().Be("https://traces.example/trace/4bf92f3577b34da6a3ce929d0e0e4736");
        trace.ModelCalls.Should().BeNull("the host has no model plane");

        var lost = await traces.ReadAsync(builder, LinkOf("run_gone"), "completed", content: true, Ct);
        lost.Steps.Should().ContainSingle().Which.Steps.Should().BeNullOrEmpty();
        lost.RunId.Should().Be("run_gone");
    }
}
