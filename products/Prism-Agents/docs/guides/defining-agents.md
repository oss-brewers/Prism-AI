# Defining agents

An agent is a name, a model, instructions, tools and the rules around them. You define it in code with `AddAgent`, or in configuration, and
the runtime checks the definition when the application starts: a definition that is not valid stops the start with every error and where it
is, rather than failing the first run.

## In code

`AddPrismAgents` registers the runtime; each `AddAgent` defines one agent.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#in-code -->
```csharp
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic();
builder.Services.AddPrismAgents(builder.Configuration)
    .AddAgent("support", agent => agent
        .WithDescription("Answers customers about their orders.")
        .WithInstructions("You help customers with their orders. Answer briefly and politely.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithFallback("anthropic/claude-haiku-5-5")
        .WithParameters(p => p with { Temperature = 0.2f, MaxOutputTokens = 800 })
        .WithLimits(l => l with { MaxSteps = 10, MaxCost = 0.50m, MaxActiveTime = TimeSpan.FromMinutes(2) })
        .AddTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly));
```

| Call | What it sets |
|---|---|
| `WithDescription` | What the agent does, in one sentence. Other agents read it when this agent is offered to them as a delegate or a handoff ([multi-agent work](multi-agent.md)) |
| `WithInstructions` | The system instructions |
| `UseModel`, `UseRoute`, `WithFallback` | The model, by Prism Gateway's connection and model name, or a route of the gateway; and the models tried in order if it fails ([models](models.md)) |
| `WithParameters` | Temperature, top-p, the most output tokens, stop sequences, the seed, the reasoning effort |
| `WithLimits` | The run's limits, starting from the deployment's defaults ([limits](#limits)) |
| `AddTool`, `AddTools` | Tools, each with its risk ([tools](tools.md)) |
| `AddGuardrail`, `AddHook` | Checks and code around the run ([guardrails and hooks](guardrails-and-hooks.md)) |
| `RequireApproval` | Which tool calls wait for a person ([approvals and questions](approvals-and-questions.md)) |
| `WithContextStrategy`, `AddContextProvider`, `AddMemory` | What the model sees of the history, and what it is told besides ([context and memory](context-and-memory.md)) |
| `WithOutput<T>` | A structured answer of a type ([structured output](#structured-output)) |
| `WithVersion` | A version of your own, instead of the hash of the definition |

`AddAgent` registers the definition with the application. To build a definition yourself, for a definition source of your own or a test, use
`AgentBuilder` directly:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#built -->
```csharp
var definition = new AgentBuilder("support")
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .WithVersion("2026-12-01")
    .Build();
```

### Versions

Every definition has a version. Without `WithVersion` it is a hash of the definition's content, so any change of the instructions, the
model, a tool's description or a rule is a new version without anyone remembering to raise a number. A run keeps the version it started
with until it ends, even across a restart or an upgrade, and a caller may ask for a version (`RunRequest.AgentVersion`). Keep a version
in your build while runs of it are unfinished: [upgrade](../operations/upgrade.md) says how to list them.

## Structured output

An agent can be required to answer with an object of a type. The JSON schema is derived from the type, and the property descriptions
become the schema's descriptions:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#structured-type -->
```csharp
public sealed record Triage(
    [property: Description("One of: billing, delivery, other.")] string Category,
    [property: Description("How urgent it is, from 1 to 5.")] int Urgency);
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#structured -->
```csharp
agents.AddAgent("triage", agent => agent
    .WithInstructions("Classify the customer's message.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .WithOutput<Triage>());
```

The answer is in `RunResult.StructuredOutput`:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#structured-read -->
```csharp
var result = await runner.RunAsync(new RunRequest
{
    Agent = "triage",
    Input = [new(ChatRole.User, "My parcel is three weeks late and nobody answers.")],
}, ct);
var triage = result.StructuredOutput?.Deserialize<Triage>();
```

By default the schema is sent with the request, which needs a model that supports structured output (`OutputMode.Native`). With
`WithOutput<T>(OutputMode.Validated)` the schema is put in the instructions instead, so any model can be used. In both modes the answer is
validated against the schema; an answer that does not match is sent back to the model to repair, up to the limit `MaxOutputRepairs` (two by
default), and then the run fails with `output.invalid`. For an application trimmed or compiled ahead of time, pass the schema yourself with
`WithOutput(name, schema, mode)`.

## Per run

A request can narrow what the definition says for one run: the version, the parameters and the limits. It can never go above the agent's or
the deployment's limits.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#per-run -->
```csharp
var result = await runner.RunAsync(new RunRequest
{
    Agent = "support",
    AgentVersion = "2026-12-01",
    Input = [new(ChatRole.User, "Where is order 42?")],
    Parameters = new ModelParameters { Temperature = 0 },
    Limits = RunLimits.Default with { MaxSteps = 5 },
}, ct);
```

## Limits

| Limit | Default | When it is reached |
|---|---|---|
| `MaxSteps` | 25 | `run.step_limit` |
| `MaxTokens` | 200,000 | `run.token_budget` |
| `MaxCost` | none | `run.cost_budget`; a model with no price in Prism Gateway then refuses the run with `limits.cost_unpriced` |
| `MaxActiveTime` | 10 minutes, not counting time waiting for a person | `run.time_limit` |
| `MaxToolCallsPerStep`, `MaxParallelToolCalls` | 16, 4 | The most tool calls one step may ask for, and how many of them run at once |
| `MaxDepth`, `MaxAgents` | 3, 8 | `run.depth_limit`, `run.agent_limit`, for agents that call agents |
| `RepeatedCallLimit` | 3 | `run.loop_detected`: the same tool called with the same arguments too many times in a row |
| `MaxOutputRepairs` | 2 | `output.invalid` |

The defaults come from `Prism:Agents:Limits`, and the ceilings, which nothing may exceed, from `Prism:Agents:Limits:Ceiling`
([the configuration reference](../operations/configuration.md)). A definition or a request above a ceiling is refused with
`limits.above_ceiling`. A tenant's settings can narrow the limits further for its own runs ([tenancy](../security/tenancy.md)).

## Agents in configuration

With `PrismAI.Agents.Declarative`, agents can be defined in configuration under `Prism:Agents:Agents:<name>`. Configuration names code, it
never defines it: the tools and context providers an agent uses are registered in code by name, and the configuration refers to them.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/DefiningAgents.cs#declarative -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddNamedTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly)
    .AddDeclarativeAgents();
```

```json
{
  "Prism": {
    "Agents": {
      "Agents": {
        "support": {
          "Description": "Answers customers about their orders.",
          "Instructions": "You help customers with their orders. Answer briefly.",
          "Model": "anthropic/claude-sonnet-5-5",
          "FallbackModels": [ "anthropic/claude-haiku-5-5" ],
          "Parameters": { "Temperature": 0.2, "MaxOutputTokens": 800 },
          "Tools": [ "order_status" ],
          "Limits": { "MaxSteps": 10, "MaxCost": 0.5 },
          "Approvals": [
            { "Tools": [ "refund_order" ], "Approvers": [ "group:support-leads" ], "Expiry": "04:00:00" }
          ]
        }
      }
    }
  }
}
```

| Key | Holds |
|---|---|
| `Version` | A version of your own; by default the hash of the section |
| `Description`, `Instructions` | As in code |
| `Model` or `Route`, `FallbackModels` | The model or route, and its fallbacks |
| `Parameters` | `Temperature`, `TopP`, `MaxOutputTokens`, `StopSequences`, `Seed`, `ReasoningEffort` |
| `Tools` | Names of tools registered with `AddNamedTool`, or of a tool provider in the container |
| `ContextProviders` | Names of context providers registered with `AddNamedContextProvider` |
| `HostedTools` | `CodeInterpreter`, `WebSearch` ([hosted tools](tools.md#hosted-tools)) |
| `Limits` | Any of the limits above |
| `Approvals` | Rules, each with `Tools` or `MinimumRisk`, `Approvers` and `Expiry` |

Every declared agent is checked when the application starts, by the same checks as an agent defined in code, and each error names its
configuration key, such as `Prism:Agents:Agents:support:Tools:0`. Configuration is read at every lookup, so a changed section is a new
version; a run in flight keeps the version it started with. `prism-agents config explain` shows what the application would start with
([the command-line tool](../operations/cli.md)).

## See also

- [The quick start](../getting-started/quick-start.md) and [the samples](../../samples/README.md).
- [Tools](tools.md), [models](models.md), [run hosts](run-hosts.md).
