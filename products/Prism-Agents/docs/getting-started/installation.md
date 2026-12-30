# Installation

Prism-Agents is a set of NuGet packages for .NET 11. You add the core package to your application, Prism Gateway for the models, and then
only the packages for what you use: a durable run host, PostgreSQL, a sandbox, MCP servers, Prism-RAG, an HTTP interface.

## What you need

- The .NET 11 SDK.
- A model provider that Prism Gateway supports, and its key. For development and tests, Prism Gateway's scripted models need neither (see
  [models](../guides/models.md) and [testing and evaluation](../guides/testing-and-evaluation.md)).
- For production: PostgreSQL 15 to 18 ([the database](../operations/database.md)). For code execution: a container engine, or a remote
  executor ([code execution](../guides/code-execution.md)).

## The smallest set

```text
dotnet add package PrismAI.Agents
dotnet add package PrismAI.Gateway
dotnet add package PrismAI.Gateway.Providers.Anthropic
dotnet add package Microsoft.Extensions.Hosting
```

That is enough for an agent with tools in a console program or a web application, with runs held in memory. [The quick start](quick-start.md)
is that program, line by line.

### Before the first release

Prism-Agents is not released yet, and neither is Prism Gateway, Prism AI Workflow or Prism-RAG: `dotnet add package` finds these packages
only in a feed that holds them. Until the first release, build them from this repository into a folder and name that folder as a package
source. In `products/Prism-Agents`:

```text
./build.ps1 gateway-feed     # Prism Gateway's packages, from ../Prism-Gateway
./build.ps1 workflow-feed    # Prism AI Workflow's packages, from ../Prism-Workflow
./build.ps1 rag-feed         # Prism-RAG's .NET client, from ../Prism-RAG
./build.ps1 pack-local       # Prism-Agents' own packages
```

Each fills `build/local-feed` with packages at the version of the source, 1.0.0. The samples in this repository reference Prism-Agents'
projects directly, so they do not need the last command; they take the other components' packages from `build/local-feed`.

## The packages of Prism-Agents

| Package | Add it when you want |
|---|---|
| `PrismAI.Agents` | Always: the runtime. Agents, tools, guardrails, hooks, approvals and questions, sessions, the in-process run host and the in-memory stores. It brings `PrismAI.Agents.Abstractions` |
| `PrismAI.Agents.Abstractions` | Only the contracts: identifiers, the error model, the options, the agent definition, the store interfaces. A library that adapts Prism-Agents to something else references this one |
| `PrismAI.Agents.Stores.PostgreSql` | Durable stores on PostgreSQL: runs, journals, sessions, tenants, the audit trail, files, with row-level security per tenant ([the database](../operations/database.md)) |
| `PrismAI.Agents.PrismWorkflow` | The durable run host on Prism AI Workflow: a run survives a restart, waits for a person without holding anything, and resumes on any instance ([run hosts](../guides/run-hosts.md)) |
| `PrismAI.Agents.Tools` | The built-in tools `http_fetch`, `file_read`, `file_write` and `file_list` ([tools](../guides/tools.md#built-in-tools)) |
| `PrismAI.Agents.Mcp` | Tools of Model Context Protocol servers ([tools](../guides/tools.md#mcp-servers)) |
| `PrismAI.Agents.PrismRag` | Retrieval and long-term memory from Prism-RAG, as the user who asked ([knowledge with Prism-RAG](../guides/knowledge-with-prism-rag.md)) |
| `PrismAI.Agents.Declarative` | Agents defined in configuration instead of code ([defining agents](../guides/defining-agents.md#agents-in-configuration)) |
| `PrismAI.Agents.Sandbox.Container` | Code a model wrote, run in a hardened container on Docker, Podman or another engine with the Docker Engine API ([code execution](../guides/code-execution.md)) |
| `PrismAI.Agents.Sandbox.Remote` | The same code run on an executor service on another machine ([code execution](../guides/code-execution.md#a-remote-executor)) |
| `PrismAI.Agents.Server` | Runs, events, approvals, questions and tenant administration over HTTP, in your ASP.NET Core application ([the HTTP interface](../operations/http-api.md)) |
| `PrismAI.Agents.OpenTelemetry` | Prism-Agents' traces and metrics in your OpenTelemetry pipeline ([telemetry](../operations/telemetry.md)) |
| `PrismAI.Agents.Testing` | A test host in one call, scripted models, record and replay, test doubles, a fake clock ([testing and evaluation](../guides/testing-and-evaluation.md)) |
| `PrismAI.Agents.Evaluation` | An agent scored over a set of cases and compared with a baseline ([testing and evaluation](../guides/testing-and-evaluation.md#evaluation)) |
| `PrismAI.Agents.Conformance` | Test suites that prove your own store, run host, tool provider or sandbox behaves as the shipped ones do ([conformance](../extending/conformance.md)) |
| `PrismAI.Agents.Cli` | The `prism-agents` command-line tool: migrations, the audit trail, configuration, tenants, evaluation ([the command-line tool](../operations/cli.md)). Install it with `dotnet tool install --global PrismAI.Agents.Cli` |
| `PrismAI.Agents.Protocols.A2A` | A preview, not part of version 1.0: agents in other processes over the Agent-to-Agent protocol ([A2A preview](../guides/a2a-preview.md)) |

Two images complete the set: the default sandbox image and the executor service, which [sandbox setup](../operations/sandbox-setup.md)
describes.

## Prism Gateway

Every model call of every agent goes through Prism Gateway, which holds the keys, the prices, the quotas and the usage ledger. Prism-Agents
never calls a provider itself. Add `PrismAI.Gateway` and a provider package of Prism Gateway, such as `PrismAI.Gateway.Providers.Anthropic`;
`PrismAI.Gateway.Testing` gives the scripted models used in tests and samples. [Models](../guides/models.md) shows how the two are wired.

## Next

- [The quick start](quick-start.md): a working agent in fewer than 20 lines.
- [Concepts](concepts.md): the words the rest of the documentation uses.
- [The documentation's index](../README.md).
