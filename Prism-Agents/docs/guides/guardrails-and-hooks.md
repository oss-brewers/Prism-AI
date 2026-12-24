# Guardrails and hooks

Both put your code into a run. A **guardrail** judges something — the input, a tool call, the output — and allows, changes, blocks or
escalates it. A **hook** runs at fixed points — before and after a run, a model call or a tool call — and may change or veto what happens.
Use a guardrail for a safety or policy check, and a hook for your application's own logic around a run.

Both fail closed. A guardrail or a hook that throws, or does not answer within its time limit, stops the operation: it is never let
through ([the fail-closed inventory](../security/fail-closed-inventory.md)).

## Guardrails

There are three stages, one interface each:

| Stage | Interface | Runs | A block |
|---|---|---|---|
| Input | `IInputGuardrail` | Before any model sees the run's input | Ends the run failed with `guardrail.blocked` |
| Tool call | `IToolCallGuardrail` | When the model asks for a call, after its arguments are checked and before it runs | Denies the call; the model reads the reason |
| Output | `IOutputGuardrail` | On the final answer | Ends the run failed with `guardrail.blocked`, and withholds the answer |

A guardrail returns a `GuardrailVerdict`:

| Verdict | Effect |
|---|---|
| `GuardrailVerdict.Allowed` | What was judged passes |
| `GuardrailVerdict.Change` | What was judged is replaced: the input's text, a call's arguments or the output. The next guardrail sees the change |
| `GuardrailVerdict.Block` | What was judged is stopped, with a reason |
| `GuardrailVerdict.Escalate` | A person decides: the tool call waits for approval under the rule the guardrail was registered with |

An input guardrail:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#input-guardrail -->
```csharp
// Blocks input that carries something shaped like a card number before any model sees it.
internal sealed partial class NoCardNumbers : IInputGuardrail
{
    public string Id => "no-card-numbers";

    public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) =>
        ValueTask.FromResult<GuardrailVerdict>(CardNumber().IsMatch(context.Text)
            ? new GuardrailVerdict.Block("The message contains a card number. Remove it and try again.")
            : GuardrailVerdict.Allowed);

    [GeneratedRegex(@"\b(?:\d[ -]?){13,19}\b")]
    private static partial Regex CardNumber();
}
```

A tool-call guardrail that sends large refunds to a person:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#tool-guardrail -->
```csharp
// Sends large refunds to a person instead of letting the model decide.
internal sealed class LargeRefunds : IToolCallGuardrail
{
    public string Id => "large-refunds";

    public ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct)
    {
        if (context.Tool.Name == "refund_order"
            && context.Arguments.TryGetProperty("amount", out var amount)
            && amount.GetDecimal() > 500m)
        {
            return ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Escalate("A refund above 500 needs a person."));
        }

        return ValueTask.FromResult(GuardrailVerdict.Allowed);
    }
}
```

An output guardrail that changes the answer:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#output-guardrail -->
```csharp
// Replaces an internal host name in the answer.
internal sealed class NoInternalHosts : IOutputGuardrail
{
    public string Id => "no-internal-hosts";

    public ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct) =>
        ValueTask.FromResult<GuardrailVerdict>(context.Output?.Contains("intranet.corp", StringComparison.OrdinalIgnoreCase) == true
            ? new GuardrailVerdict.Change(JsonSerializer.SerializeToElement(context.Output.Replace("intranet.corp", "[internal]", StringComparison.OrdinalIgnoreCase)), "Internal host name removed.")
            : GuardrailVerdict.Allowed);
}
```

### Registering guardrails

A guardrail added to the `AddPrismAgents` builder applies to every agent of the deployment, and runs before the agent's own:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#register-guardrails -->
```csharp
// For every agent of the deployment:
agents.AddGuardrail(new NoCardNumbers());

// For one agent:
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddTool(ToolFunctions.Create(Tools.RefundOrder, "refund_order"), ToolRisk.StateChanging)
    .AddGuardrail(new LargeRefunds(), escalateTo: rule => rule.AssignTo("group:refund-leads"))
    .AddGuardrail(new NoInternalHosts())
    .ReleaseOutput(OutputRelease.AfterGuardrails));
```

`escalateTo` is the approval rule that an `Escalate` verdict uses: who decides, and until when ([approvals](approvals-and-questions.md#approval-rules)).

### Streaming and output guardrails

By default the answer streams to the caller as the model writes it (`OutputRelease.Streaming`); if an output guardrail then blocks it, the
caller has already seen the text, the run ends failed and its result withholds the output. With `ReleaseOutput(OutputRelease.AfterGuardrails)`
nothing reaches the caller until the output guardrails have passed it, at the price of the delay. Choose it when an answer that is later
blocked must never be seen.

Every verdict other than an allow is an event of the run (`GuardrailVerdictEvent`), a record in the audit trail (`guardrail.verdict`) and
the metric `prism.agents.guardrail.verdicts`.

## Hooks

| Interface | Before | After |
|---|---|---|
| `IRunHook` | After the run is admitted, before it starts: may change the input, or veto the run | When the run has an answer: may change the output |
| `IModelCallHook` | Before each model call: may change the request | After it: may change the response |
| `IToolCallHook` | Before a call is screened by the policy and guardrails: may change the arguments, or veto the call | When the tool has returned: may change the result |

Each method returns a `HookDecision`: `Continue`, `Change` with an edit, or `Veto` with a reason. A veto of a run or a model call ends the
run failed with `hook.vetoed`; a veto of a tool call denies the call, and the model reads the reason.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#hook -->
```csharp
// Adds the customer's tier to every run's input, and records each refund call.
internal sealed class SupportHooks : IRunHook, IToolCallHook
{
    public ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct) =>
        ValueTask.FromResult(HookDecision<RunEdit>.Change(new RunEdit
        {
            Input = [new(Microsoft.Extensions.AI.ChatRole.System, "The customer is on the gold tier."), .. context.Input],
        }));

    public ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct) =>
        ValueTask.FromResult(HookDecision<RunOutputEdit>.Continue);

    public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct) =>
        ValueTask.FromResult(context.Tool == "refund_order" && context.Risk == ToolRisk.Destructive
            ? HookDecision<ToolCallEdit>.Veto("Refunds may not be destructive here.")
            : HookDecision<ToolCallEdit>.Continue);

    public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct) =>
        ValueTask.FromResult(HookDecision<ToolResultEdit>.Continue);
}
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/GuardrailsAndHooks.cs#register-hooks -->
```csharp
var hooks = new SupportHooks();
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddHook((IRunHook)hooks)
    .AddHook((IToolCallHook)hooks)
    .WithHookTimeout(TimeSpan.FromSeconds(5)));
```

Each hook has ten seconds by default (`WithHookTimeout`). A hook added to the `AddPrismAgents` builder applies to every agent.

What a hook decided is journalled with the step, so a step that is replayed after a crash does not ask the hook again, and the hook does
not need to be idempotent for that reason.

## See also

- [Tools](tools.md): the tool policy, which runs beside the guardrails.
- [Approvals and questions](approvals-and-questions.md): what an escalation becomes.
- [Testing and evaluation](testing-and-evaluation.md): test doubles for guardrails and approvals.
