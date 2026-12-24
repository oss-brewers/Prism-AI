# Concepts

The words the rest of the documentation uses, on one page. Each section links to the guide that goes further.

## Agent, definition and version

An **agent** is a model, its instructions, its tools and the rules around them, under a name such as `support`. You describe it with
`AddAgent` in code, or in configuration ([defining agents](../guides/defining-agents.md)). What you describe is its **definition**.

Each definition has a **version**: one you give it, or a hash of its content. A run keeps the version it started with to its end, even if
the definition changes or the application is upgraded meanwhile. `prism-agents runs versions` lists the versions that still have runs to
finish ([upgrade](../operations/upgrade.md)).

## Run, step and journal

A **run** is one task given to an agent: the input, the work, the result. You start one with `IAgentRunner`:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/GettingStarted/Concepts.cs#run-once -->
```csharp
var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest
{
    Agent = "helper",
    Input = [new(ChatRole.User, "What is the weather in Pune?")],
}, ct);
Console.WriteLine($"{result.Status}: {result.Output}");
```

A run goes forward in **steps**. A step is one call of the model and the tool calls it asks for. After every step the runtime writes what
happened to the run's **journal** before it goes on, so a run that is interrupted continues from its last step, and a tool call whose result
is in the journal is not made again.

A run has a **status**: `Pending`, `Running`, `WaitingForApproval`, `WaitingForInput`, `Suspended`, then one of the ends `Completed`,
`Failed` or `Cancelled`. A failed run carries an error code from [the error catalogue](../reference/error-codes.md), which says what
happened and whether trying again can succeed.

While it runs, a run emits **events**: text as the model writes it, a tool starting and ending, an approval requested, the end with its
usage and cost. You can read them as they come, or later from any sequence number ([run hosts](../guides/run-hosts.md#events-and-streaming)).

## Limits and budgets

Every run has **limits**: the steps, the tokens, the cost, the active time, the tool calls per step, the depth of agents calling agents. The
deployment sets defaults and ceilings, an agent or a request can narrow them, and nothing can raise them above the ceiling. A run that
reaches one ends with a code that names it, such as `run.step_limit` or `run.cost_budget` ([defining agents](../guides/defining-agents.md#limits)).

## Session

A **session** is a conversation: the runs that follow one another, each seeing the turns before it. A run without a session starts a new
one; the next run names it to continue ([sessions](../guides/sessions.md)). How much of a long history the model sees is the agent's
**context strategy**; what it is told besides is given by **context providers** and **memory** ([context and memory](../guides/context-and-memory.md)).

## Tool and risk

A **tool** is a function the model may ask to call: a method of your application, a built-in tool, a tool of an MCP server, code run in a
sandbox, or another agent. Every tool declares its **risk**:

| Risk | Meaning | By default |
|---|---|---|
| `ReadOnly` | Reads and changes nothing | Retried on a transient failure; may run beside other calls |
| `StateChanging` | Changes something inside your system | Not retried, because a retry would repeat the change |
| `Destructive` | Destroys something, or does something visible outside your system | Not retried |

The risk decides retries, whether calls may run in parallel, and which approval rules apply. There is no default risk: a tool without one is
refused ([tools](../guides/tools.md)).

## Approval and question

An **approval** is a person's decision on a tool call before it runs: approve, approve with changed arguments, or reject. Rules say which
calls need one, who may decide and until when. A **question** is the agent asking the user for something it lacks. While a run waits for
either, it is parked and holds no thread ([approvals and questions](../guides/approvals-and-questions.md)).

## Guardrail and hook

A **guardrail** checks the input, a tool call or the output, and allows, blocks, changes or escalates it to a person. A **hook** is your
code at fixed points of a run, before and after the run, a step or a tool call, which may change or veto what happens
([guardrails and hooks](../guides/guardrails-and-hooks.md)). If either fails or does not answer in time, the operation is stopped, never let
through ([the fail-closed inventory](../security/fail-closed-inventory.md)).

## Run host

The **run host** is what advances runs. The **in-process host** is the default: runs live in your process, and a run that is not finished
when the process stops ends with `host.lost`. The **Prism AI Workflow host** is durable: a run survives a restart, waits for days for a
person, and resumes on any instance of your application ([run hosts](../guides/run-hosts.md)).

## Store

**Stores** keep runs, journals, sessions, tenants, the audit trail and files. The in-memory stores are for development and tests, and are
refused in production; the PostgreSQL stores are for everything else ([the database](../operations/database.md)).

## Tenant

A **tenant** is a customer of your application whose data is kept apart from every other's. Every run, session, file and audit record belongs
to one tenant, which is resolved from the caller. A tenant has its own settings, quotas and approval policy, which can narrow the
deployment's and never widen them. A single-tenant application uses one tenant, `default` ([tenancy](../security/tenancy.md)).

Who may do what is decided by **permissions**, such as `runs.read` or `approvals.decide`, which your application's authorizer grants
([permissions](../reference/permissions.md)).

## Sandbox

A **sandbox** runs code a model wrote, away from your process, your network and your other tenants, within limits of time, memory, disk and
network. Its **isolation level** says how strong the separation is: a shared kernel, a user-space kernel (gVisor) or a virtual machine
([code execution](../guides/code-execution.md), [what each isolation level stops](../security/sandbox-isolation-levels.md)).

## Prism Gateway

Every model call goes through **Prism Gateway**, which holds the keys, the model catalogue, the prices, the quotas and the usage ledger. An
agent names its model by connection and model, such as `anthropic/claude-sonnet-5-5`, or by a route ([models](../guides/models.md)).
