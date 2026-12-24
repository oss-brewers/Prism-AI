# Code execution

An agent can write a program and run it: to analyse a file, compute a number, draw a chart. The program runs in a **sandbox**, away from your
process, your network, your secrets and your other tenants, within limits of time, memory, processes, disk and output. This page is how to
use it in an application; [sandbox setup](../operations/sandbox-setup.md) is how an operator prepares the machines, and
[what each isolation level stops](../security/sandbox-isolation-levels.md) is what the separation is worth.

## The tool

Code execution is one tool, `execute_code`, and it is off unless an agent adds it. Choose a sandbox provider, then add the tool:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/CodeExecution.cs#container -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddContainerSandbox(builder.Configuration)
    .AddAgent("analyst", agent => agent
        .WithInstructions("You analyse the user's files by writing Python and running it with execute_code. Save charts as SVG files.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .AddCodeExecution());
```

The model calls `execute_code` with a language (Python or JavaScript), the code, and the files it needs. Each call:

1. passes the tool pipeline like any other call. Its risk is `StateChanging`, so approval rules and guardrails can be written against it;
2. runs in the sandbox of the run's session, which keeps the files the program wrote between calls of the same session until it has been
   unused for `Prism:Agents:Sandbox:IdleLimit` (10 minutes);
3. copies the files it names in from the [file store](files.md), and stores what the program left as files of the run;
4. returns the program's output, exit code and new files to the model, and is audited as `sandbox.execution`.

An agent that adds the tool is refused when the application starts unless a registered provider can meet its policy, so a missing engine is
found at start-up, not at the first call.

## Providers

| Provider | Package | Runs code |
|---|---|---|
| Container | `PrismAI.Agents.Sandbox.Container` | In a hardened container on Docker, Podman or another engine with the Docker Engine API, on the same machine or one it can reach. Settings under `Prism:Agents:Sandbox:Container` |
| Remote | `PrismAI.Agents.Sandbox.Remote` | On the executor service, on another machine, over the remote sandbox protocol. Settings under `Prism:Agents:Sandbox:Remote` |
| Fake | `PrismAI.Agents.Testing` | Nowhere: scripted results, for tests |

### A remote executor

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/CodeExecution.cs#remote -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddRemoteSandbox(builder.Configuration);
```

The executor's address is `Prism:Agents:Sandbox:Remote:Url`, and its token is the name of a secret in `TokenSecret`. An `http` address is
refused unless `AllowPlainHttp` is set for that executor alone, which the start-up log then names. The executor reports the isolation level
it gives; the remote provider trusts at most `TrustedIsolation`. The protocol is [the remote sandbox protocol](../sandbox-protocol.md).

## Policy: isolation, limits and network

The deployment's policy is in `Prism:Agents:Sandbox`. A tenant's settings and an agent's definition can tighten it, never loosen it:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/CodeExecution.cs#policy -->
```csharp
agents.AddAgent("analyst", agent => agent
    .WithInstructions("You analyse data with Python.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddCodeExecution(tool => tool.Timeout = TimeSpan.FromMinutes(5))
    .WithSandbox(new SandboxPolicy
    {
        MinimumIsolation = SandboxIsolation.UserSpaceKernel,
        Limits = SandboxLimits.Default with { WallClock = TimeSpan.FromMinutes(4), MemoryBytes = 1024L * 1024 * 1024 },
        NetworkDestinations = [new SandboxDestination("pypi.org", 443)],
    })
    .RequireApproval(rule => rule.ForTool("execute_code").AssignTo("group:data-leads")));
```

| Part | Default |
|---|---|
| Minimum isolation | `UserSpaceKernel` (gVisor) when the deployment has several tenants; `SharedKernel` when it is single-tenant. A sandbox below the minimum runs nothing: `sandbox.isolation_too_low`. A multi-tenant deployment that lowers it to `SharedKernel` is warned at every start |
| Limits | One processor, 60 s of processor time and 60 s of wall clock, 512 MiB of memory, 64 processes, 256 MiB of work disk and 64 MiB of temporary disk, 1 MiB of output, 16 MiB a file |
| Network | None. A destination (`host:port`) must be listed by the deployment in `Prism:Agents:Sandbox:AllowedDestinations` and allowed by the tenant's or the agent's policy; the sandbox then reaches it through a proxy, and nothing else |

The level a provider gives is measured, not assumed: `prism-agents sandbox probe` creates a sandbox and prints the level it finds
([the command-line tool](../operations/cli.md)). If the level cannot be established, no code runs.

## What can go wrong

| Code | Meaning |
|---|---|
| `sandbox.unavailable` | No provider can run the code now: the engine or the executor cannot be reached. A retry can succeed |
| `sandbox.isolation_too_low` | The provider gives less isolation than the policy's minimum |
| `sandbox.image_not_pinned` | An image is named without its digest |
| `file.limit_exceeded` | A file in or out is larger than the limits |

A program that runs out of time, memory or processes is not an error of the run. The sandbox stops it, and the tool's result tells the
model: `status` is `timed_out` when the wall clock ran out (`failed` for any other non-zero exit), `limitsReached` names the limits it hit
(`WallClock`, for example), and `stdout` and `stderr` hold what it printed before it was stopped; after a timeout, `sandboxReset` says that
the sandbox was started afresh. The model reads that and may try again. All codes are in [the error codes](../reference/error-codes.md).

The [CodeInterpreter sample](../../samples/CodeInterpreter) puts a file in and gets a chart out.
