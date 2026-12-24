# Prism AI Suite

The **Prism AI Suite** is a family of .NET products and shared components built on [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) (MAF) and `Microsoft.Extensions.AI`, designed for organizations that want to run accountable AI on their own infrastructure with **PostgreSQL** and a model endpoint as the only mandatory dependencies.

![Prism AI Suite Overview](design/architecture/images/prism-suite-overview.svg)

## Products & Components

The suite is organized into four stacked layers: three products and, beneath them, a shared model-access component:

| Layer / Role | Name | Responsibility | Directory | Status (2026-12-24) |
|---|---|---|---|---|
| **Knowledge & Experience** | **Prism-RAG** | Connectors, ingestion, document intelligence, cited retrieval, memory, assistants, search apps, visual canvas, and React web client | [`products/Prism-RAG/`](products/Prism-RAG/README.md) | Built (131 work packages: 19 done, 112 in review); preparing 1.0 |
| **Agents** | **Prism-Agents** | Governed agent runtime: loop controls, budgets, tool & MCP policy, code sandbox, guardrails, audit trail, and evaluation kit | [`products/Prism-Agents/`](design/Prism-Agents/architecture/prism-agents-architecture.md) | Built on .NET 11: 96 work packages, 11 done, 83 in review; not released |
| **Runs** | **Prism AI Workflow** | Durable execution, leases, checkpoints, approval gates (quorum, deadlines, segregation of duties), event triggers, and operator console | [`products/Prism-Workflow/`](products/Prism-Workflow/README.md) | `PrismAI.Workflow` 1.0.0 built on .NET 11 with the suite's changes, not released; latest published: Prism Flowline 1.1.1 |
| **Model Access** | **Prism Gateway** | Unified `IChatClient` and `IEmbeddingGenerator` access, tenant credentials, capability checks, retry/fallback, rate limits, usage & cost ledger | [`products/Prism-Gateway/`](products/Prism-Gateway/README.md) | Built on .NET 11 as 1.0.0-alpha.1: 62 work packages, 45 done, 13 in review; not released |

Each product is designed to be useful on its own and to compose cleanly through named seams:
- **Prism-RAG** uses **Prism-Agents** for governed agent execution and **Prism AI Workflow** for durable pipelines and approvals.
- **Prism-Agents** uses **Prism AI Workflow** for durable runs and human-in-the-loop approvals, and **Prism-RAG** (via REST/MCP) for knowledge and memory.
- **Prism AI Workflow** uses **Prism Gateway** for the model calls of its workflows.
- **Prism Gateway** provides a single path to language models (Anthropic, OpenAI / OpenAI-compatible endpoints, and Ollama) across all Prism products, and depends on none of them.

## Repository Layout

```text
Prism-Suite/
├── design/              Suite-level architecture, change documents, and the design of Prism-Agents and Prism Gateway
├── products/            The four components, side by side
│   ├── Prism-RAG/       Prism-RAG specs, design, implementation plan, .NET solution & web client
│   ├── Prism-Agents/    Prism-Agents .NET solution, samples, images, host, and deployment
│   ├── Prism-Workflow/  Prism AI Workflow .NET solution, service host, stores, and tests
│   └── Prism-Gateway/   Prism Gateway .NET solution, host, console, samples, and deployment
├── tools/               Every script the design documents use: figures, diagrams, plan checks, generated pages (see tools/README.md)
└── references/          Local upstream reference clones (git-ignored)
```

## Architecture & Documentation

- **[Strategic Product Architecture](design/architecture/prism-suite-architecture.md)** — Layering, seams (`S1`–`S10`), suite contract (tenant, run ID, W3C `traceparent`, OpenTelemetry conventions, audit record, outbound guard, configuration), operating model, and deployment profiles (`Minimal`, `Standard`, `Scale`).
- **[Suite at a Glance](design/architecture/prism-suite-at-a-glance.html)** — Visual overview page of the suite.
- **[Simplification Plan](design/design-changes/prism-suite-simplification-plan.md)** — Phased plan to eliminate overlap across the products so each concern has one owner.

## Building & Running Existing Codebases

### Prism AI Workflow

Requires the **.NET 11 SDK**:

```bash
cd products/Prism-Workflow
dotnet restore Prism.Workflows.slnx
dotnet build Prism.Workflows.slnx
dotnet test Prism.Workflows.slnx
```

Start the reference HTTP host:

```bash
dotnet run --project src/Prism.Workflows.Service/Prism.Workflows.Service.csproj
```

See [`products/Prism-Workflow/README.md`](products/Prism-Workflow/README.md) for NuGet packages, container usage, and authoring workflows in C# or JSON DSL.

### Prism-RAG

Requires **.NET SDK 10.0.400**, **Node.js 22.22.2+**, and **PowerShell 7**:

```powershell
cd products/Prism-RAG/Prism-RAG
./build.ps1 restore
./build.ps1 verify
./build.ps1 test-unit
```

See [`products/Prism-RAG/README.md`](products/Prism-RAG/README.md) and [`products/Prism-RAG/Prism-RAG/docs/quickstart.md`](products/Prism-RAG/Prism-RAG/docs/quickstart.md) for full details.

## License

- **Prism AI Workflow**: Apache-2.0 from release 1.0.0 ([`products/Prism-Workflow/LICENSE`](products/Prism-Workflow/LICENSE))
- **Prism-RAG**: Apache-2.0 ([`products/Prism-RAG/LICENSE`](products/Prism-RAG/LICENSE))
- **Prism-Agents** & **Prism Gateway**: Apache-2.0 (per architecture/requirements specifications)
