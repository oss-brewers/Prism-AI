# Testing and evaluation

Agents are tested at two levels. **Tests** check that your composition does what you mean — the right tool is called with the right
arguments, an approval is asked, a limit stops a run — with a scripted model, so they are fast, free and repeatable. **Evaluation** checks
how well an agent does on a set of realistic cases with its real model, and whether a change made it better or worse.

| Package | Gives |
|---|---|
| `PrismAI.Agents.Testing` | `AgentTestHost` (the whole runtime in memory, on a fake clock), scripted models, fake tools, a scripted approver, a fake sandbox provider, record and replay, assertions on a run |
| `PrismAI.Agents.Evaluation` | Evaluation sets as files, built-in evaluators, model-graded evaluators, reports and baselines; `prism-agents eval` runs them |

Every example on this page is run by Prism-Agents' documentation tests, so it is known to pass.

## A test with a scripted model

`AgentTestHost` composes the runtime as a host would, with in-memory stores and a fake clock, and no network. A scripted model plays a list
of steps: a tool call, an answer, an error. Fake tools return what you tell them and record their calls.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Testing/TestingExamples.cs#scripted -->
```csharp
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
```

The assertions on a run (`ShouldHaveEndedWith`, `ShouldHaveCalled`, `ShouldNotHaveCalled` and others) throw `AgentTestAssertionException`
with the run's steps in the message, so a failing test shows what the agent did.

What else the host offers:

| Builder method | For |
|---|---|
| `WithComposition` | Your own composition, as the host composes it, so the test runs your real agent definitions |
| `WithModel`, `WithModels`, `WithModelGateway` | Scripted models by name (`scripted/<name>`), or a Prism Gateway of your own |
| `WithTool`, `WithTools` | Fake or recorded tools, available to `AddTool` |
| `WithApprover` | A scripted approver that approves, edits or rejects each approval as the test says |
| `WithTenant` | The tenant the runs belong to; `TwoTenantFixture` gives two tenants for isolation tests |
| `WithOptions`, `WithServices` | Settings and services, such as `FakeSandboxProvider` for code execution |
| `WithPostgreSql` | The PostgreSQL stores, in a fresh database on a server you name, or in a PostgreSQL container the host starts and removes |
| `StartingAt` | The fake clock's start; `Advance` moves it, to test expiries and time limits without waiting |

## Record and replay

A test against the real model is slow and costs money, and its answers change. Record it once, then replay it offline: a cassette holds
the model exchanges and the tool results.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Testing/TestingExamples.cs#record -->
```csharp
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
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Testing/TestingExamples.cs#replay -->
```csharp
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
```

In replay, a model request or a tool call the cassette does not hold fails the test (`VerifyReplay`, `VerifyNoMisses`), so a change of the
agent's instructions or tools is noticed: record again when the change is intended. Cassettes are JSON files; commit them beside the test.
They hold what the model and tools said, so record against test data, not a real customer's.

## Evaluation

An evaluation set is a file of cases: an input, an optional history, tags, and what is expected. A case passes when every expectation
holds, and the report gives a score from 0 to 1.

```json
{
  "name": "support-orders",
  "agent": "support",
  "cases": [
    {
      "id": "where-is-my-order",
      "input": "Where is order 42?",
      "tags": ["orders"],
      "expect": { "status": "completed", "tools": { "called": ["find_order"] }, "output": { "contains": ["shipped"] }, "maxSteps": 2 }
    }
  ]
}
```

| Expectation | Checks |
|---|---|
| `status`, `endReason` | How the run ended |
| `tools` | `called`, `notCalled`, and `order` of tool calls |
| `output` | `equals`, `contains`, `matches` (a regular expression) or `schema` (a JSON schema for structured output) |
| `citations` | That the answer cites its sources (`required`), and which (`sources`) |
| `maxCost`, `maxSteps`, `maxTokens` | The run's budget |

A key that is not one of these is an error, so a misspelt expectation never passes unchecked. A set can be a `.json` file, a `.jsonl` file
of one case per line, or a folder of such files. A set may also ask for model-graded evaluators by name (`graders`), which need a judging
model.

In a test, run a set against a host and compare it with a baseline:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Testing/TestingExamples.cs#evaluate -->
```csharp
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
```

## `prism-agents eval`

The command-line tool runs a set against your host's composition (see [deployment](../operations/deployment.md#the-hosts-composition)):
live, with the composition's real models, or offline from a cassette.

```text
prism-agents eval --set evals/support --host ./bin/Release/net11.0/MyHost.dll --report out/eval --fail-under 0.9
prism-agents eval --set evals/support --host ./MyHost.dll --cassette evals/support.cassette.json --baseline evals/baseline.json --tolerance 0.05
prism-agents eval --set evals/support --host ./MyHost.dll --judge anthropic/claude-sonnet-5-5 --claim tenant_id=acme --update-baseline --baseline evals/baseline.json
```

| Option | Does |
|---|---|
| `--set` | The set: a file or a folder |
| `--agent`, `--tag` | Which agent, and which cases by tag |
| `--cassette` | Replays the models from a cassette, offline |
| `--judge` | The judging model of the model-graded evaluators, as `connection/model`, through the host's Prism Gateway |
| `--claim`, `--tenant` | The runs' caller, from which the host resolves their tenant |
| `--report`, `--store` | Writes the report as `<set>.json` and `<set>.md`, and to the reporting store of `Microsoft.Extensions.AI.Evaluation` |
| `--fail-under` | Exits with 1 when the score is under this |
| `--baseline`, `--tolerance`, `--update-baseline` | Exits with 1 when the score falls more than the tolerance below the baseline's; writes the baseline when the report is no worse |

Run `eval` with a cassette on every pull request, and live on a schedule, to catch a change of model behaviour. Every option is in
[the command-line tool](../operations/cli.md).

## Testing your adapters

If you implement an extension point — a store, a run host, a sandbox provider, a tool package — prove it with its conformance kit:
[the conformance kits](../extending/conformance.md).
