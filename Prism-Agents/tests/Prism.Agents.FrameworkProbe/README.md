# Prism.Agents.FrameworkProbe

A console program that runs Microsoft Agent Framework's tool loop against a scripted model and prints what it observes. It is the evidence for the behaviours B1 to B11 of the [agent runtime design](../../design/04-agent-runtime.md), section 12, on which the design of one step per segment rests.

It calls no model and opens no connection. A scripted `IChatClient` plays the model's part.

## What it is, and what it is not yet

The design names this project as the framework probe: a test project that fails the build when a member or a behaviour that Prism-Agents relies on has changed (PLT-8). Today it is the behaviour half of that, as a program that prints observations and always exits with 0. Still to do:

- Turn each observation into a test that fails when the behaviour changes.
- Add the member checks of the design's section 12, starting from Prism-RAG's probe.
- Run it in the pipeline against the lowest and the highest supported framework version.

## Versions

The packages are pinned exactly in the project file: `Microsoft.Extensions.AI` and its abstractions at 11.0.1, and `Microsoft.Agents.AI`, its abstractions and `Microsoft.Agents.AI.Workflows` at 1.29.0, the suite's pinned version. The probe targets .NET 11, as every build of the suite's products does. It was first run at 1.28.0 on .NET 10; the run at 1.29.0 observed the same 218 agent-loop statements with the same answers.

## Running it

From the `Prism-Agents` folder:

```
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe -- B1 B6
```

With no argument every scenario runs. The scenario ids are `B1 B2 B5 B6 B7 B8 E B3 B4 X1 X2 WF`.

The output ends with a summary. Each line states something and says whether it was observed: `[TRUE ]` or `[FALSE]`. A `[FALSE]` is not a failure. "The custom invoker was called for the unknown function" is `[FALSE]`, for example, and that is the behaviour the design relies on.

## Scenarios

The scenario ids are the probe's own. The last column gives the behaviour of the design's section 12 that each one supports.

| Scenario | Shows | Design |
|---|---|---|
| `B1` | `Terminate` set on the last call of a response ends the loop with no second model call, in serial and concurrent invocation, streaming and not. The event logs of its streaming runs show what a caller receives, and when | B1, B9, B10 |
| `B2` | `Terminate` set on the first of three calls: serial invocation stops there, concurrent invocation has already entered all three | B2 |
| `B3` | With `UseProvidedChatClientAsIs` the agent adds no function invocation of its own | B3 |
| `B4` | `RunAsync` with no new message continues from a history that ends with tool results | B4 |
| `B5` | In streaming mode nothing is invoked before the inner stream has ended | B5, B9 |
| `B6` | A call to a function that is not among the tools; and what the client does when nothing set `Terminate` and `MaximumIterationsPerRequest` is 1 | B6, B7 |
| `B7` | The values a custom invoker sees on `FunctionInvocationContext` | B6 |
| `B8` | What becomes the result when the invoker returns a value, null, or a `FunctionResultContent` | B11 |
| `E` | An exception that leaves the invoker before and after it has set `Terminate` | B8 |
| `X1` | The whole flow through `ChatClientAgent`: one model call for each run, and a second run with no new message | Section 5 |
| `X2` | A session serialised and restored after a run that `Terminate` ended | B10 |
| `WF` | What Prism AI Workflow relies on in `Microsoft.Agents.AI.Workflows`: the five protected hooks its framework-executor adapter forwards by reflection, and whether any has a public equivalent (WF1); typed executor binding (WF2); one checkpoint per superstep and a resume from one (WF3); a request port that ends the stream without blocking and a response that resumes it (WF4); a halt inside a delivery (WF5). Contributed by Prism AI Workflow's change plan, work package W0.2, so that one probe serves every component | Prism AI Workflow, FL-3 |

## The adapter check

`adapter-check/` is a second, separate program. It asks one question outside the two pinned libraries: does the OpenAI client of `Microsoft.Extensions.AI.OpenAI` 11.0.1 still send a function call that the function-invoking client has marked `InformationalOnly`, when history is replayed? It does. An in-memory HTTP handler answers every request, so nothing leaves the process.

```
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe/adapter-check
```

The other provider clients have not been checked. The design gives that to `TCK-MODEL`.

## Recorded results

`results/1.29.0/` holds the run at the current pins, on .NET 11.0.0: 241 statements, of which 210 were observed and 31 were not. The 218 agent-loop statements are those of the 1.28.0 run, with the same answers; the 23 others are the `WF` scenarios, whose five `[FALSE]` say that no hook has a public equivalent yet. `results/1.28.0/` holds the earlier output, on .NET 10.0.16:

| File | Content |
|---|---|
| `out.txt` | The full output: the versions loaded, then every scenario with its event log |
| `summary.txt` | The summary at its end: 218 statements, of which 192 were observed and 26 were not |
| `adapter-check.txt` | The output of the adapter check |

Two runs differ only in the order of events that happen concurrently, and in generated identifiers. The summary is the same each time. A run at another version goes in a folder of its own beside this one.
