# Prism AI Suite

The **Prism AI Suite** is a family of .NET 10 products and shared components built on [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) (MAF) and `Microsoft.Extensions.AI`, designed for organizations that want to run accountable AI on their own infrastructure with **PostgreSQL** and a model endpoint as the only mandatory dependencies.

![Prism AI Suite Overview](design/architecture/images/prism-suite-overview.svg)

## Products & Components

The suite is organized into three stacked product layers and a shared model-access component:

| Layer / Role | Name | Responsibility | Directory | Status (2026-12-22) |
|---|---|---|---|---|
| **Knowledge & Experience** | **Prism-RAG** | Connectors, ingestion, document intelligence, cited retrieval, memory, assistants, search apps, visual canvas, and React web client | [`Prism-RAG/`](Prism-RAG/README.md) | Built (131 work packages: 19 done, 112 in review); preparing 1.0 |
| **Agents** | **Prism-Agents** | Governed agent runtime: loop controls, budgets, tool & MCP policy, code sandbox, guardrails, audit trail, and evaluation kit | [`Prism-Agents/`](design/Prism-Agents/architecture/prism-agents-architecture.md) | Architecture, design, and requirements (draft) |
| **Runs** | **Prism AI Workflow** | Durable execution, leases, checkpoints, approval gates (quorum, deadlines, segregation of duties), event triggers, and operator console | [`Prism-Workflow/`](Prism-Workflow/README.md) | Published as Prism Flowline 1.1.1; preparing `PrismAI.Workflow` 1.0.0 |
| **Model Access** | **Prism Gateway** | Unified `IChatClient` and `IEmbeddingGenerator` access, tenant credentials, capability checks, retry/fallback, rate limits, usage & cost ledger | [`Prism-Gateway/`](design/Prism-Gateway/product/requirements/system-requirements.md) | Requirements and design (draft) |

Each product is designed to be useful on its own and to compose cleanly through named seams:
- **Prism-RAG** uses **Prism-Agents** for governed agent execution and **Prism AI Workflow** for durable pipelines and approvals.
- **Prism-Agents** uses **Prism AI Workflow** for durable runs and human-in-the-loop approvals, and **Prism-RAG** (via REST/MCP) for knowledge and memory.
- **Prism Gateway** provides a single path to language models (Anthropic, OpenAI / OpenAI-compatible endpoints, and Ollama) across all Prism products.

## Repository Layout

```text
Prism-Suite/
├── docs/                Suite-level documentation: architecture, simplification plan, and diagrams
├── Prism-RAG/           Prism-RAG specs, design, implementation plan, .NET solution & web client
├── Prism-Agents/        Prism-Agents requirements, architecture, design docs, and framework probe
├── Prism-Workflow/      Prism AI Workflow .NET solution, service host, stores, and tests
├── Prism-Gateway/       Prism Gateway requirements, architecture, and design docs
├── tools/               Scripts for generating suite figures and overview pages
└── references/          Local upstream reference clones (git-ignored)
```

## Architecture & Documentation

- **[Strategic Product Architecture](design/architecture/prism-suite-architecture.md)** — Layering, seams (`S1`–`S7`), suite contract (tenant, run ID, W3C `traceparent`, OpenTelemetry conventions, audit record, outbound guard, configuration), operating model, and deployment profiles (`Minimal`, `Standard`, `Scale`).
- **[Suite at a Glance](design/architecture/prism-suite-at-a-glance.html)** — Visual overview page of the suite.
- **[Simplification Plan](design/design-changes/prism-suite-simplification-plan.md)** — Phased plan to eliminate overlap across the products so each concern has one owner.

## Building & Running Existing Codebases

### Prism AI Workflow

Requires the **.NET 10 SDK**:

```bash
cd Prism-Workflow
dotnet restore Prism.Workflows.slnx
dotnet build Prism.Workflows.slnx
dotnet test Prism.Workflows.slnx
```

Start the reference HTTP host:

```bash
dotnet run --project src/Prism.Workflows.Service/Prism.Workflows.Service.csproj
```

See [`Prism-Workflow/README.md`](Prism-Workflow/README.md) for NuGet packages, container usage, and authoring workflows in C# or JSON DSL.

### Prism-RAG

Requires **.NET SDK 10.0.400**, **Node.js 22.22.2+**, and **PowerShell 7**:

```powershell
cd Prism-RAG/Prism-RAG
./build.ps1 restore
./build.ps1 verify
./build.ps1 test-unit
```

See [`Prism-RAG/README.md`](Prism-RAG/README.md) and [`Prism-RAG/Prism-RAG/docs/quickstart.md`](Prism-RAG/Prism-RAG/docs/quickstart.md) for full details.

## License

- **Prism AI Workflow**: Apache-2.0 from release 1.0.0 ([`Prism-Workflow/LICENSE`](Prism-Workflow/LICENSE))
- **Prism-RAG**: Apache-2.0 ([`Prism-RAG/LICENSE`](Prism-RAG/LICENSE))
- **Prism-Agents** & **Prism Gateway**: Apache-2.0 (per architecture/requirements specifications)
