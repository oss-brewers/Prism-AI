# Prism AI Suite

The **Prism AI Suite** is five .NET components, built on [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) (MAF) and `Microsoft.Extensions.AI`, for organizations that want to build and run accountable AI on their own infrastructure, with **PostgreSQL** and a model endpoint as the only mandatory dependencies.

People build AI solutions without code in **Prism AI Studio**. Studio publishes what they build onto three engines: **Prism-Agents** runs governed agents, **Prism AI Workflow** keeps runs alive across restarts and approvals, and **Prism-RAG** supplies knowledge. Every model call passes **Prism Gateway**.

![Prism AI Suite Overview](design/architecture/images/prism-suite-overview.svg)

## Products & Components

Five components in four layers. Prism AI Workflow and Prism-RAG share a layer, side by side.

| Layer | Name | Responsibility | Code | Design | Status (2026-12-25) |
|---|---|---|---|---|---|
| **Experience & composition** | **Prism AI Studio** | The no-code canvas for agents, teams of agents, flows and context layers; publication as immutable versions; apps (chat, API, webhooks, schedules, channels); accounts, workspaces and roles; one console | [`products/Prism-Studio/`](products/Prism-Studio) | [`design/Prism-Studio/`](design/Prism-Studio/README.md) | Begun: 87 work packages, 5 done |
| **Agents** | **Prism-Agents** | Governed agent runtime: loop controls, budgets, tool and MCP policy, code sandbox, guardrails, approvals of tool calls, the audit store, evaluation kit; optional server and operator console | [`products/Prism-Agents/`](products/Prism-Agents/docs/README.md) | [`design/Prism-Agents/`](design/Prism-Agents/README.md) | Built on .NET 11: 98 work packages, 65 done, 33 in review; not released |
| **Runs** | **Prism AI Workflow** | Durable execution: leases, checkpoints, approval gates (quorum, deadlines, segregation of duties), event triggers, PostgreSQL stores, operator console | [`products/Prism-Workflow/`](products/Prism-Workflow/README.md) | [change document](design/design-changes/prism-ai-workflow-changes.md) | `PrismAI.Workflow` 1.0.0 built on .NET 11 with the suite's changes, not released; latest published: Prism Flowline 1.1.1 |
| **Context** | **Prism-RAG** | The knowledge backend: connectors, ingestion, document intelligence, templates and skills, compiled knowledge, retrieval strategies (hybrid, graph, corrective, agentic), cited answers, memory; REST, MCP and a .NET client | [`products/Prism-RAG/`](products/Prism-RAG/README.md) | [`products/Prism-RAG/design/`](products/Prism-RAG/design/README.md) | Being changed from the platform as built (tagged `prism-rag-platform-fixed-point`) into the context layer: 58 work packages, progress in [STATUS](products/Prism-RAG/design/implementation/STATUS.md) |
| **Model access** | **Prism Gateway** | One path to models: providers and connections, tenant credentials, capability checks, retry and fallback, rate limits, usage and cost ledger, quotas; optional OpenAI-shaped host and console | [`products/Prism-Gateway/`](products/Prism-Gateway/README.md) | [`design/Prism-Gateway/`](design/Prism-Gateway/README.md) | Built on .NET 11 as 1.0.0-alpha.1: 62 work packages, 45 done, 13 in review; not released |

How they depend on one another (dependencies point down, and nothing points up):

- **Prism AI Studio** uses every component. It supplies published agents to Prism-Agents and flows to Prism AI Workflow through their own source interfaces, publishes templates to Prism-RAG, and sets up each workspace's models in Prism Gateway. It runs nothing itself. A solution is complete with or without Prism-RAG.
- **Prism-Agents** uses **Prism AI Workflow** for durable runs and approvals of tool calls, and **Prism-RAG** for knowledge and memory, as the user who asked. In one process it also supplies the agent behind Prism-RAG's agentic retrieval.
- **Prism AI Workflow** can run a Prism-Agents agent as a workflow step, and asks **Prism-RAG** for cited evidence.
- **Prism Gateway** carries every model call of every component, and depends on none of them.

The seams between components (`S1` to `S15`), their contracts and their state are in section 4 of the [suite architecture](design/architecture/prism-suite-architecture.md).

The Prism-RAG side of this picture is a proposal: the owner's decisions on Prism-RAG's change into the context layer are still open (section 12.2 of the suite architecture). Until it changes, Prism-RAG is the platform it was built as, and its experience has not yet moved to Prism AI Studio.

## Repository Layout

```text
Prism-Suite/
├── design/                     Specifications: requirements, architecture, design, plans
│   ├── architecture/           The suite architecture and its figures
│   ├── design-changes/         The simplification plan, and the change documents for Prism AI Workflow and Prism-RAG
│   ├── Prism-Studio/           Prism AI Studio: requirements, architecture, design, low-level design, plan
│   ├── Prism-Agents/           Prism-Agents: requirements, architecture, design, plan
│   ├── Prism-RAG/              Prism-RAG as the context layer: requirements, architecture, design, low-level design, plan
│   └── Prism-Gateway/          Prism Gateway: requirements, architecture, design, plan
├── products/                   The five components, side by side
│   ├── Prism-Studio/           Prism AI Studio .NET solution and host
│   ├── Prism-Agents/           Prism-Agents .NET solution, samples, images, host, deployment and docs
│   ├── Prism-Workflow/         Prism AI Workflow .NET solution, service host, stores, tests and docs
│   ├── Prism-RAG/              Prism-RAG as built: .NET solution, web client, and its own docs
│   └── Prism-Gateway/          Prism Gateway .NET solution, host, console, samples, deployment and docs
├── tools/                      Every script the documents use: figures, diagrams, plan checks, generated pages (see tools/README.md)
└── references/                 Local upstream reference clones (git-ignored)
```

## Architecture & Documentation

- **[Strategic Product Architecture](design/architecture/prism-suite-architecture.md)** — the five components and their layers, one owner for every concern, the seams (`S1`–`S15`), a request end to end, the suite contract (tenant, run ID, W3C `traceparent`, OpenTelemetry conventions, audit record, outbound guard, configuration), the operating model, deployment profiles (`Minimal`, `Standard`, `Scale`), suite requirements, and the owner's decisions.
- **[Suite at a Glance](design/architecture/prism-suite-at-a-glance.html)** — the illustrated page of the suite.
- **[Simplification Plan](design/design-changes/prism-suite-simplification-plan.md)** — the phased plan to remove overlap so that each concern has one owner. It is written for four components and has not yet been revised for Prism AI Studio.
- **Change documents** — [Prism AI Workflow](design/design-changes/prism-ai-workflow-changes.md) (made) and [Prism-RAG](design/design-changes/prism-rag-changes.md) (proposed).
- **[API surface report](design/design-changes/prism-suite-api-surface.md)** — where the five components' HTTP interfaces overlap, the API conventions proposed for the suite contract, and API documentation with Scalar (proposed).
- **Each component's design set** — [Prism AI Studio](design/Prism-Studio/README.md), [Prism-Agents](design/Prism-Agents/README.md), [Prism-RAG](products/Prism-RAG/design/README.md), [Prism Gateway](design/Prism-Gateway/README.md).

## Building

Every component except Prism-RAG needs the **.NET 11 SDK** (`global.json` pins 11.0.100). Integration tests that use PostgreSQL also need a container engine.

### Prism AI Workflow

```bash
cd products/Prism-Workflow
dotnet build Prism.Workflows.slnx
dotnet test Prism.Workflows.slnx
dotnet run --project src/Prism.Workflows.Service/Prism.Workflows.Service.csproj   # the reference host
```

See [`products/Prism-Workflow/README.md`](products/Prism-Workflow/README.md) for packages, container use, and authoring workflows in C# or as a JSON document.

### Prism Gateway, Prism-Agents and Prism AI Studio

Each has a `build.ps1` (PowerShell 7) in its folder:

```powershell
cd products/Prism-Gateway; ./build.ps1 build; ./build.ps1 test-unit; ./build.ps1 verify
cd products/Prism-Agents;  ./build.ps1 build; ./build.ps1 test-unit; ./build.ps1 verify
cd products/Prism-Studio;  ./build.ps1 feeds; ./build.ps1 build     # feeds packs Prism Gateway, Prism AI Workflow and Prism-Agents into local feeds
```

Prism-Agents builds against Prism Gateway's and Prism AI Workflow's packages; its `gateway-feed` and `workflow-feed` targets pack them from this repository. `./build.ps1` with no target lists the targets in Prism AI Studio. See [`products/Prism-Gateway/README.md`](products/Prism-Gateway/README.md) and [`products/Prism-Agents/docs/README.md`](products/Prism-Agents/docs/README.md).

### Prism-RAG

Requires **.NET SDK 10.0.400**, **Node.js 22.22.2+**, and **PowerShell 7**:

```powershell
cd products/Prism-RAG/Prism-RAG
./build.ps1 restore
./build.ps1 verify
./build.ps1 test-unit
```

See [`products/Prism-RAG/README.md`](products/Prism-RAG/README.md) and [`products/Prism-RAG/Prism-RAG/docs/quickstart.md`](products/Prism-RAG/Prism-RAG/docs/quickstart.md).

## License

Apache-2.0 for every component: [Prism AI Studio](products/Prism-Studio/NOTICE), [Prism-Agents](products/Prism-Agents/NOTICE), [Prism-RAG](products/Prism-RAG/LICENSE), [Prism Gateway](products/Prism-Gateway/NOTICE), and [Prism AI Workflow](products/Prism-Workflow/LICENSE) from its release 1.0.0 (Prism Flowline's releases stay MIT). The repository's [`LICENSE`](LICENSE) covers the rest.
