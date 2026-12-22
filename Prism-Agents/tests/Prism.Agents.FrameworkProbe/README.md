# Prism.Agents.FrameworkProbe

A console program that runs Microsoft Agent Framework's tool loop against a scripted model and prints what it observes. It is the evidence for the behaviours B1 to B11 of the [agent runtime design](../../design/04-agent-runtime.md), section 12, on which the design of one step per segment rests.

It calls no model and opens no connection. A scripted `IChatClient` plays the model's part.

## What it is, and what it is not yet

The design names this project as the framework probe: a test project that fails the build when a member or a behaviour that Prism-Agents relies on has changed (PLT-8). Today it is the behaviour half of that, as a program that prints observations and always exits with 0. Still to do:

- Turn each observation into a test that fails when the behaviour changes.
- Add the member checks of the design's section 12, starting from Prism-RAG's probe.
- Run it in the pipeline against the lowest and the highest supported framework version.

## Versions

The four packages are pinned exactly in the project file: `Microsoft.Extensions.AI` and its abstractions at 11.0.1, `Microsoft.Agents.AI` and its abstractions at 1.28.0. The requirements ask for Agent Framework 1.29 or later, so the first thing to do with this probe is to change those versions and run it again.

## Running it

From the `Prism-Agents` folder:

```
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe -- B1 B6
```

With no argument every scenario runs. The scenario ids are `B1 B2 B5 B6 B7 B8 E B3 B4 X1 X2`.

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

## The adapter check

`adapter-check/` is a second, separate program. It asks one question outside the two pinned libraries: does the OpenAI client of `Microsoft.Extensions.AI.OpenAI` 11.0.1 still send a function call that the function-invoking client has marked `InformationalOnly`, when history is replayed? It does. An in-memory HTTP handler answers every request, so nothing leaves the process.

```
dotnet run -c Release --project tests/Prism.Agents.FrameworkProbe/adapter-check
```

The other provider clients have not been checked. The design gives that to `TCK-MODEL`.

## Recorded results

`results/1.28.0/` holds the output of a run at the pinned versions, on .NET 10.0.16:

| File | Content |
|---|---|
| `out.txt` | The full output: the versions loaded, then every scenario with its event log |
| `summary.txt` | The summary at its end: 218 statements, of which 192 were observed and 26 were not |
| `adapter-check.txt` | The output of the adapter check |

Two runs differ only in the order of events that happen concurrently, and in generated identifiers. The summary is the same each time. A run at another version goes in a folder of its own beside this one.
