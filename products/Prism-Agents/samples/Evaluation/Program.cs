// Evaluation (design 13, section 7): the support agent's evaluation set (cases.json) runs against the agent as the application composes it
// (SupportAgent.Compose), each case a run; the built-in evaluators score the end, the tools called and their order, the output and the
// budget; the report is compared with the committed baseline (baseline.json), and a regression fails, as a pipeline's
// `prism-agents eval --fail-under` does.
//
//   dotnet run                       runs the set, prints the report and the comparison; exit code 1 on a regression
//   dotnet run -- --update-baseline  writes baseline.json in the current folder from this run
//
// Offline: the testing package's host, whose scripted model answers each case in order. A pipeline records a cassette of real model calls
// once (AgentCassette) and replays it on every pull request.
using Microsoft.Extensions.AI;
using Prism.Agents;
using Prism.Agents.Evaluation;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Testing.ScriptedSteps;

var set = await EvaluationSet.LoadAsync(Path.Combine(AppContext.BaseDirectory, "cases.json"));
await using var host = await AgentTestHost.Create()
    .WithModel("helper",
        ToolCall("find_order", new { number = "42" }), ToolCall("refund_order", new { number = "42" }), Answer("Order 42 is refunded; the money is on its way."),
        ToolCall("find_order", new { number = "7" }), Answer("Your order 7 shipped on Monday."))
    .WithComposition(SupportAgent.Compose)
    .BuildAsync();

// One case at a time, so that the scripted model's answers meet their cases in order.
var report = await EvaluationRunner.For(host, set.Agent).WithCases(set).WithConcurrency(1).WithExecutionName("sample").RunAsync();
foreach (var result in report.Cases)
{
    Console.WriteLine($"{result.Case}: {(result.Passed ? "passed" : "FAILED")} ({result.Score:0.00}; {result.Steps} step(s); {string.Join(", ", result.Metrics.Select(m => $"{m.Name} {(m.Passed ? "ok" : "no")}"))})");
}

Console.WriteLine($"Score {report.Score:0.00}: {report.Passed} of {report.Cases.Count} case(s) passed.");
if (args.Contains("--update-baseline"))
{
    await EvaluationBaseline.FromReport(report).SaveAsync(Path.Combine(Environment.CurrentDirectory, "baseline.json"));
    Console.WriteLine("baseline.json written.");
    return 0;
}

var comparison = (await EvaluationBaseline.LoadAsync(Path.Combine(AppContext.BaseDirectory, "baseline.json"))).Compare(report, tolerance: 0.05);
foreach (var line in comparison.Describe())
{
    Console.WriteLine($"  {line}");
}

Console.WriteLine(comparison.Passed ? "No regression against the baseline." : "A regression against the baseline.");
return comparison.Passed ? 0 : 1;

/// <summary>The application's composition of its agent: the same code registers it in the application and in the evaluation.</summary>
internal static class SupportAgent
{
    public static void Compose(PrismAgentsBuilder agents) => agents.AddAgent("support", agent => agent
        .UseModel("scripted/helper")
        .WithInstructions("You help customers with their orders. Find an order before you refund it.")
        .AddTool(AIFunctionFactory.Create((string number) => $"Order {number}: shipped on Monday.", "find_order", "Finds an order."), ToolRisk.ReadOnly)
        .AddTool(AIFunctionFactory.Create((string number) => $"Order {number} refunded.", "refund_order", "Refunds an order."), ToolRisk.StateChanging));
}
