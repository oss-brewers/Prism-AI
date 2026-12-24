using Prism.Agents.Evaluation;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Testing;

// The code of docs/guides/testing-and-evaluation.md. Each method is what the body of a test would be; SnippetRunTests runs them, so
// that the guide's code is known to pass.
internal static class TestingExamples
{
    public static async Task ScriptedRunAsync(CancellationToken ct)
    {
        #region scripted
        // The model is scripted: first it calls find_order, then it answers. The tool is a fake that returns a fixed result.
        var findOrder = new FakeTool("find_order", "Finds an order by its number.").Returns("Order 42: shipped on Monday.");
        await using var host = await AgentTestHost.Create()
            .WithModel("helper",
                ScriptedSteps.ToolCall("find_order", new { number = "42" }),
                ScriptedSteps.Answer("Order 42 shipped on Monday."))
            .WithTool(findOrder)
            .WithAgent("support", agent => agent
                .UseModel("scripted/helper")
                .WithInstructions("You help customers with their orders.")
                .AddTool(findOrder, ToolRisk.ReadOnly))
            .BuildAsync(ct);

        var run = await host.RunAsync("support", "Where is order 42?", ct);

        run.ShouldHaveEndedWith(RunEndReason.Completed)
            .ShouldHaveCalled("find_order", new { number = "42" }, times: 1)
            .ShouldNotHaveCalled("refund_order");
        Console.WriteLine(run.Output);   // Order 42 shipped on Monday.
        #endregion
    }

    public static async Task RecordAndReplayAsync(string cassettePath, CancellationToken ct)
    {
        #region record
        // Record once, against the models the host composes and the real tool; the cassette holds the model exchanges and the tool results.
        var cassette = new AgentCassette();
        var recording = new RecordingToolSet(cassette, [new FakeTool("find_order").Returns("Order 42: shipped on Monday.")]);
        await using (var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("Order 42 shipped on Monday."))
            .WithTools(recording)
            .WithAgent("support", a => a.UseModel("scripted/helper").WithInstructions("You help customers.").AddTool(recording["find_order"], ToolRisk.ReadOnly))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(ct))
        {
            await host.RunAsync("support", "Where is order 42?", ct);
            await host.SaveCassetteAsync(cassettePath, ct);
        }
        #endregion

        #region replay
        // Replay offline: no model, no tool; a request or a call the cassette does not hold fails the test.
        var recorded = await AgentCassette.LoadAsync(cassettePath, ct);
        var replay = new ReplayToolSet(recorded);
        await using var offline = await AgentTestHost.Create()
            .WithTools(replay)
            .WithAgent("support", a => a.UseModel("scripted/helper").WithInstructions("You help customers.").AddTool(replay["find_order"], ToolRisk.ReadOnly))
            .WithCassette(recorded, CassetteMode.Replay)
            .BuildAsync(ct);
        var again = await offline.RunAsync("support", "Where is order 42?", ct);
        offline.VerifyReplay();
        replay.VerifyNoMisses();
        #endregion
        _ = again;
    }

    public static async Task<bool> EvaluateAsync(string folder, CancellationToken ct)
    {
        var setPath = Path.Combine(folder, "cases.json");
        await File.WriteAllTextAsync(setPath, """
            {
              "name": "support-orders",
              "agent": "support",
              "cases": [
                {
                  "id": "where-is-my-order",
                  "input": "Where is order 42?",
                  "expect": { "status": "completed", "tools": { "called": ["find_order"] }, "output": { "contains": ["shipped"] }, "maxSteps": 2 }
                }
              ]
            }
            """, ct);
        var baselinePath = Path.Combine(folder, "baseline.json");

        #region evaluate
        var set = await EvaluationSet.LoadAsync(setPath, ct);
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("Order 42 shipped on Monday."))
            .WithComposition(agents => agents.AddAgent("support", a => a
                .UseModel("scripted/helper")
                .WithInstructions("You help customers with their orders.")
                .AddTool(new FakeTool("find_order", "Finds an order.").Returns("Order 42: shipped on Monday."), ToolRisk.ReadOnly)))
            .BuildAsync(ct);

        var report = await EvaluationRunner.For(host, set.Agent).WithCases(set).WithConcurrency(1).RunAsync(ct);
        Console.WriteLine($"Score {report.Score:0.00}: {report.Passed} of {report.Cases.Count} case(s) passed.");
        await report.SaveAsync(folder, ct: ct);   // <set>.json and <set>.md

        if (!File.Exists(baselinePath))
        {
            await EvaluationBaseline.FromReport(report).SaveAsync(baselinePath, ct);
        }

        var comparison = (await EvaluationBaseline.LoadAsync(baselinePath, ct)).Compare(report, tolerance: 0.05);
        foreach (var line in comparison.Describe())
        {
            Console.WriteLine(line);
        }
        #endregion
        return comparison.Passed;
    }
}
