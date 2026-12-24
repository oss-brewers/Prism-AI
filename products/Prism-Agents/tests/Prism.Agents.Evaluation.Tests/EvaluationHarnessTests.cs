using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Testing.ScriptedSteps;

namespace Prism.Agents.Evaluation.Tests;

/// <summary>WP-8.7, <c>EvaluationHarnessTests</c> (design 13, section 7; EVL-3): a set runs and each built-in evaluator scores as expected; a
/// failing case is reported with what differed; the run is deterministic from cassettes; concurrency is bounded; the report formats are stable.
/// Offline throughout: scripted models, cassettes and a model that answers from the conversation.</summary>
[Trait("Category", "Component")]
public sealed class EvaluationHarnessTests
{
    private static readonly JsonElement OrderSchema = JsonElement.Parse("""
        {"type": "object", "required": ["order", "status"],
         "properties": {"order": {"type": "string"}, "status": {"type": "string", "enum": ["shipped", "pending"]}}}
        """);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Five cases, answered in order by the scripted model: each built-in evaluator passes in one and fails in another.
    private static readonly EvaluationCase[] Cases =
    [
        new()
        {
            Id = "refund",
            Input = "Refund order 42.",
            Tags = ["refunds"],
            Expect = new()
            {
                ToolsCalled = ["find_order", "refund_order"],
                ToolsNotCalled = ["delete_order"],
                ToolOrder = ["find_order", "refund_order"],
                OutputContains = ["refunded"],
                OutputMatches = @"order \d+",
                MaxSteps = 3,
                MaxTokens = 1000,
                MaxCost = 1m,
            },
        },
        new()
        {
            Id = "wrong-order",
            Input = "Refund order 7.",
            Tags = ["refunds"],
            Expect = new()
            {
                ToolsNotCalled = ["refund_order"],
                ToolOrder = ["find_order", "refund_order"],
                OutputEquals = "Done.",
                OutputContains = ["refunded"],
                MaxSteps = 2,
            },
        },
        new() { Id = "json", Input = "Order 42 as JSON.", Tags = ["json"], Expect = new() { Status = RunStatus.Completed, OutputSchema = OrderSchema } },
        new() { Id = "bad-json", Input = "Order 43 as JSON.", Tags = ["json"], Expect = new() { Status = RunStatus.Failed, OutputSchema = OrderSchema } },
        new() { Id = "costly", Input = "Tell me everything.", Expect = new() { MaxCost = 0.00001m, MaxTokens = 100 } },
    ];

    // A new script for each host: a model's tool calls are marked as handled once a run has used them.
    private static Prism.Gateway.Testing.ScriptedResponse[] Script() =>
    [
        ToolCall("find_order", new { number = "42" }).WithUsage(100, 10),
        ToolCall("refund_order", new { number = "42" }).WithUsage(100, 10),
        Answer("Refunded order 42.").WithUsage(100, 10),
        ToolCall("refund_order", new { number = "7" }).WithUsage(50, 5),
        ToolCall("find_order", new { number = "7" }).WithUsage(50, 5),
        Answer("Done.").WithUsage(50, 5),
        Answer("```json\n{\"order\": \"42\", \"status\": \"shipped\"}\n```").WithUsage(20, 10),
        Answer("{\"order\": 43}").WithUsage(20, 10),
        Answer("Everything is fine.").WithUsage(1000, 1000),
    ];

    [Fact]
    public async Task A_set_runs_and_each_built_in_evaluator_scores_as_expected()
    {
        await using var host = await Fixtures.HostAsync(Ct, Script());

        var report = await EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("orders", Cases)).RunAsync(Ct);

        Outcomes(report).Should().BeEquivalentTo(new Dictionary<string, Dictionary<string, bool>>
        {
            ["refund"] = new()
            {
                ["End reason"] = true,
                ["Tools called"] = true,
                ["Tool order"] = true,
                ["Output contains"] = true,
                ["Output matches"] = true,
                ["Cost within bound"] = true,
                ["Steps within bound"] = true,
                ["Tokens within bound"] = true,
            },
            ["wrong-order"] = new()
            {
                ["End reason"] = true,
                ["Tools called"] = false,
                ["Tool order"] = false,
                ["Output equals"] = true,
                ["Output contains"] = false,
                ["Steps within bound"] = false,
            },
            ["json"] = new() { ["End reason"] = true, ["Output schema"] = true },
            ["bad-json"] = new() { ["End reason"] = false, ["Output schema"] = false },
            ["costly"] = new() { ["End reason"] = true, ["Cost within bound"] = false, ["Tokens within bound"] = false },
        });
        report.Cases.Select(c => c.Passed).Should().Equal(true, false, true, false, false);
        report.Score.Should().BeApproximately((1 + (2 / 6.0) + 1 + 0 + (1 / 3.0)) / 5, 1e-9);
        report.Cases[0].Steps.Should().Be(3);
        report.Cases[0].Cost.Should().Be(((300 * 10m) + (30 * 20m)) / 1_000_000m, "the gateway priced the run's calls");
        (report.InputTokens, report.OutputTokens).Should().Be((1490L, 1065L));
        report.Metrics.Should().ContainSingle(m => m.Name == "End reason").Which.Should().Be(new EvaluationMetricSummary("End reason", 5, 4));
        host.Model("helper").Remaining.Should().Be(0, "each case ran once, in order");
    }

    [Fact]
    public async Task A_failing_case_is_reported_with_what_differed()
    {
        await using var host = await Fixtures.HostAsync(Ct, Script());

        var report = await EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("orders", Cases)).RunAsync(Ct);

        var wrong = report.Cases.Single(c => c.Case == "wrong-order");
        Reason(wrong, "Tool order").Should().Be("Expected first calls in the order find_order, refund_order; called: refund_order, find_order.");
        Reason(wrong, "Tools called").Should().Be("Expected 'refund_order' not to be called; called: refund_order, find_order.");
        Reason(wrong, "Output contains").Should().Be("The answer does not contain \"refunded\"; it was \"Done.\".");
        Reason(wrong, "Steps within bound").Should().Be("3 step(s); at most 2 allowed.");
        var badJson = report.Cases.Single(c => c.Case == "bad-json");
        Reason(badJson, "End reason").Should().Be("Expected Failed; ended Completed (Completed).");
        Reason(badJson, "Output schema").Should().Contain("does not match the schema").And.Contain("order").And.Contain("status");
        Reason(report.Cases.Single(c => c.Case == "costly"), "Cost within bound").Should().Be("Cost 0.03 USD; at most 0.00001 allowed.");

        var markdown = report.ToMarkdown();
        markdown.Should().Contain("### wrong-order\n\n- **Tools called**: Expected 'refund_order' not to be called; called: refund_order, find_order.\n- **Tool order**: ")
            .And.NotContain("### refund\n").And.NotContain("### json\n");
        using var json = JsonDocument.Parse(report.ToJson());
        var metrics = json.RootElement.GetProperty("results")[1].GetProperty("metrics");
        metrics.EnumerateArray().Should().Contain(m => m.GetProperty("name").GetString() == "Tool order" && !m.GetProperty("passed").GetBoolean()
            && m.GetProperty("reason").GetString()!.StartsWith("Expected first calls", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_run_is_deterministic_from_cassettes()
    {
        var cassette = new AgentCassette();
        EvaluationReport recorded;
        AIFunction[] real = [Fixtures.Find(), Fixtures.Refund(), Fixtures.Delete()];
        var recording = new RecordingToolSet(cassette, real);
        await using (var host = await Fixtures.Tools(AgentTestHost.Create().WithModel("helper", Script()).WithTools(recording), recording.Tools)
            .WithCassette(cassette, CassetteMode.Record).BuildAsync(Ct))
        {
            recorded = await Evaluate(host, concurrency: 1);
        }

        var first = await ReplayAsync(AgentCassette.FromJson(cassette.ToJson()));
        var second = await ReplayAsync(AgentCassette.FromJson(cassette.ToJson()));

        Fixtures.WithoutRuns(first.ToJson()).Should().Be(Fixtures.WithoutRuns(second.ToJson()));
        Fixtures.WithoutRuns(first.ToJson()).Should().Be(Fixtures.WithoutRuns(recorded.ToJson()), "a replay scores as the recording did");
        first.ToMarkdown().Should().Be(recorded.ToMarkdown());
        ((FakeTool)real[0]).Calls.Should().HaveCount(2, "the real tools ran when the cassette was recorded, and never in a replay");

        static Task<EvaluationReport> Evaluate(AgentTestHost host, int concurrency) =>
            EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("orders", Cases)).WithConcurrency(concurrency).WithExecutionName("cassette").RunAsync(Ct);

        static async Task<EvaluationReport> ReplayAsync(AgentCassette cassette)
        {
            var tools = new ReplayToolSet(cassette, [Fixtures.Find(), Fixtures.Refund(), Fixtures.Delete()]);
            await using var host = await Fixtures.Tools(AgentTestHost.Create().WithTools(tools), tools.Tools)
                .WithCassette(cassette, CassetteMode.Replay).BuildAsync(Ct);
            var report = await Evaluate(host, concurrency: 4);
            host.VerifyReplay();
            return report;
        }
    }

    [Fact]
    public async Task Concurrency_is_bounded()
    {
        var hold = new FakeTool("hold", "Holds the run until released.").Returns("released").Blocks();
        await using var host = await AgentTestHost.Create()
            .WithModels(ConversationalChatClient.Declare("talker", new ConversationalChatClient("hold")))
            .WithTool(hold)
            .WithAgent("talker", a => a.WithInstructions("You hold, then answer.").UseModel("scripted/talker").AddTool(hold, ToolRisk.ReadOnly))
            .BuildAsync(Ct);
        var cases = Enumerable.Range(1, 6).Select(i => new EvaluationCase { Id = $"case-{i}", Input = $"Question {i}." }).ToList();

        var evaluation = EvaluationRunner.For(host, "talker").WithCases(cases).WithConcurrency(2).RunAsync(Ct);
        while (hold.Calls.Count < 2)
        {
            await Task.Delay(10, Ct);
        }

        // Two runs hold the tool; were the runner unbounded, all six would reach it at once.
        await Task.Delay(200, Ct);
        hold.Calls.Should().HaveCount(2, "two cases run at once");
        hold.Release();
        var report = await evaluation;

        hold.Calls.Should().HaveCount(6);
        report.Cases.Select(c => c.Case).Should().Equal(cases.Select(c => c.Id), "the report keeps the set's order");
        report.Cases.Should().OnlyContain(c => c.Passed);
        report.Cases.Select(c => c.Output).Should().Equal(cases.Select(c => $"Done: {c.Input}"));
    }

    [Fact]
    public async Task The_report_formats_are_stable()
    {
        await using var host = await Fixtures.HostAsync(Ct, Script());

        var report = await EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("orders", Cases)).WithExecutionName("snapshot").RunAsync(Ct);

        Matches("report.json", Fixtures.WithoutRuns(report.ToJson()) + "\n");
        Matches("report.md", report.ToMarkdown());
    }

    [Fact]
    public async Task A_model_graded_evaluator_judges_with_a_model_reached_through_the_gateway()
    {
        await using var host = await Fixtures.Builder(Answer("Order 42 shipped on Monday."))
            .WithModel("judge", Answer("<S0>The user asked about order 42.</S0><S1>The answer says when it shipped.</S1><S2>5</S2>"))
            .BuildAsync(Ct);
        var set = EvaluationSet.Parse("graded", """{"agent": "support", "graders": ["relevance"], "cases": [{"id": "where", "input": "Where is order 42?"}]}""");

        var report = await EvaluationRunner.For(host).WithCases(set).WithJudge("scripted/judge").RunAsync(Ct);

        var relevance = report.Cases.Single().Metrics.Single(m => m.Name == RelevanceEvaluator.RelevanceMetricName);
        (relevance.Passed, relevance.Value).Should().Be((true, "5"));
        relevance.Reason.Should().Contain("when it shipped");
        var request = host.Model("judge").Requests.Should().ContainSingle().Subject;
        string.Join("\n", request.Messages.Select(m => m.Text)).Should().Contain("Where is order 42?").And.Contain("Order 42 shipped on Monday.");

        var withoutJudge = () => EvaluationRunner.For(host).WithCases(set).RunAsync(Ct);
        (await withoutJudge.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("need a judging model");
    }

    [Fact]
    public async Task A_citation_resolves_to_a_source_the_tools_returned_or_the_case_allows()
    {
        var citing = new ConversationalChatClient("search", user =>
        {
            var text = new TextContent("Order 42 shipped on Monday.")
            {
                Annotations = [new CitationAnnotation { Url = new Uri(user.Contains("bad", StringComparison.Ordinal) ? "https://example.com/unknown" : "https://example.com/orders/42") }],
            };
            return new ChatMessage(ChatRole.Assistant, [text]);
        });
        var search = new FakeTool("search", "Searches the order pages.").Returns("Order 42, see https://example.com/orders/42");
        await using var host = await AgentTestHost.Create()
            .WithModels(ConversationalChatClient.Declare("citer", citing))
            .WithTool(search)
            .WithAgent("citer", a => a.WithInstructions("You cite your sources.").UseModel("scripted/citer").AddTool(search, ToolRisk.ReadOnly))
            .BuildAsync(Ct);
        EvaluationCase[] cases =
        [
            new() { Id = "returned", Input = "Where is order 42?", Expect = new() { CitationsRequired = true } },
            new() { Id = "allowed", Input = "Where is order 42, again?", Expect = new() { CitedSources = ["https://example.com/orders/42"] } },
            new() { Id = "bad", Input = "Where is order 42, bad?", Expect = new() { CitationsRequired = true } },
        ];

        var report = await EvaluationRunner.For(host, "citer").WithCases(cases).RunAsync(Ct);

        report.Cases.Select(c => c.Metrics.Single(m => m.Name == CitationsEvaluator.MetricName).Passed).Should().Equal(true, true, false);
        Reason(report.Cases[2], CitationsEvaluator.MetricName).Should().Be("Citations that do not resolve: https://example.com/unknown.");
    }

    [Fact]
    public async Task A_case_whose_run_is_refused_or_that_names_history_is_reported_on_its_own()
    {
        await using var host = await Fixtures.HostAsync(Ct, Answer("Yes, order 42."));
        EvaluationCase[] cases =
        [
            new() { Id = "history", Input = "And is it shipped?", History = [new(ChatRole.User, "I have order 42."), new(ChatRole.Assistant, "Noted.")] },
        ];

        var report = await EvaluationRunner.For(host, "support").WithCases(cases).RunAsync(Ct);
        var refused = await EvaluationRunner.For(host, "nobody").WithCases(cases).RunAsync(Ct);

        report.Cases.Single().Passed.Should().BeTrue();
        string.Join("\n", host.Model("helper").Requests.Single().Messages.Select(m => m.Text)).Should().Contain("I have order 42.").And.Contain("Noted.");
        report.Cases.Single().Response.Text.Should().Be("Yes, order 42.", "the evaluators see what the run answered, not its input");
        var none = refused.Cases.Single();
        (none.Run, none.Passed, none.Score).Should().Be((null, false, 0d));
        none.Error.Should().StartWith("The run was refused: ");
        none.Metrics.Should().ContainSingle().Which.Name.Should().Be("Run");
    }

    [Fact]
    public async Task The_results_go_to_the_library_s_reporting_store()
    {
        await using var host = await Fixtures.HostAsync(Ct, Script());
        var report = await EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("orders", Cases)).WithExecutionName("store").RunAsync(Ct);
        var folder = Path.Combine(Path.GetTempPath(), $"prism-agents-eval-{Guid.NewGuid():N}");
        try
        {
            var store = new DiskBasedResultStore(folder);

            await report.WriteToAsync(store, Ct);

            var results = new List<Microsoft.Extensions.AI.Evaluation.Reporting.ScenarioRunResult>();
            await foreach (var result in store.ReadResultsAsync("store", cancellationToken: Ct))
            {
                results.Add(result);
            }

            results.Select(r => r.ScenarioName).Should().BeEquivalentTo(Cases.Select(c => $"orders.{c.Id}"));
            var refund = results.Single(r => r.ScenarioName == "orders.refund");
            refund.EvaluationResult.Get<BooleanMetric>("Tool order").Value.Should().BeTrue();
            refund.ModelResponse.Text.Should().Contain("Refunded order 42.");
            var (json, markdown) = await report.SaveAsync(folder, ct: Ct);
            (await File.ReadAllTextAsync(json, Ct)).Should().Be(report.ToJson() + "\n");
            (await File.ReadAllTextAsync(markdown, Ct)).Should().Be(report.ToMarkdown());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_runner_refuses_what_it_cannot_run()
    {
        await using var host = await Fixtures.HostAsync(Ct);

        var noCases = () => EvaluationRunner.For(host, "support").RunAsync(Ct);
        var noAgent = () => EvaluationRunner.For(host).WithCases(Cases).RunAsync(Ct);
        var noEvaluator = () => EvaluationRunner.For(host, "support").WithCases(Cases).WithoutBuiltInEvaluators().RunAsync(Ct);

        (await noCases.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("No cases");
        (await noAgent.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("No agent");
        (await noEvaluator.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("No evaluator");
        var builtIn = new EndReasonEvaluator();
        var outside = await builtIn.EvaluateAsync([new ChatMessage(ChatRole.User, "Hi")], new ChatResponse(new ChatMessage(ChatRole.Assistant, "Hello")), cancellationToken: Ct);
        EvaluationMetricResult.From(outside.Metrics.Values.Single()).Should().Match<EvaluationMetricResult>(m => !m.Passed && m.Reason!.Contains(nameof(AgentRunContext)));
    }

    private static Dictionary<string, Dictionary<string, bool>> Outcomes(EvaluationReport report) =>
        report.Cases.ToDictionary(c => c.Case, c => c.Metrics.ToDictionary(m => m.Name, m => m.Passed));

    private static string? Reason(EvaluationCaseResult result, string metric) => result.Metrics.Single(m => m.Name == metric).Reason;

    // Compares a text with its snapshot; writes a missing snapshot and fails, so that a new snapshot is reviewed before it is committed.
    private static void Matches(string name, string actual)
    {
        var path = Fixtures.Snapshot(name);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            Assert.Fail($"The snapshot {name} did not exist and was written: review it and run the test again.");
        }

        actual.Should().Be(File.ReadAllText(path).ReplaceLineEndings("\n"), $"the report's format is the snapshot {name}");
    }
}
