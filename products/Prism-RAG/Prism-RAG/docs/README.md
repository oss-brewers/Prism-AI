# Prism-RAG documentation

Prism-RAG is a self-hostable knowledge and agent platform for .NET. You give it your documents, such as PDFs, Office files, web pages, mailboxes and wikis. It reads them carefully and turns them into searchable knowledge. Assistants and agents then answer questions from that knowledge and cite the exact passages they used. It runs on .NET 10, Microsoft Agent Framework and `Microsoft.Extensions.AI`. Every external dependency is a replaceable plugin, and PostgreSQL is the only thing you must provide.

> **Project status: under construction.** Implementation started on 2026-11-24. The platform core (accounts, workspaces, API keys, administration, the plugin system, the hosts, the command-line tool and the web shell) is built. Documents, retrieval, chat and agents are designed in full but **not yet built**. Every page in this wiki says which parts are available and which are still designed. See [What works today](current-status.md) for the current picture.

## Start here

Pick the row that describes you. Each path is a reading order; you can stop when you have what you need.

| You are… | You want to… | Read, in order |
|---|---|---|
| **Trying it** | Run it and get a first cited answer | [Quick start](quickstart.md) |
| **New to all of this** | Understand what the platform is and what "RAG" means | [What is Prism-RAG?](getting-started/what-is-prism-rag.md) → [Core concepts](getting-started/core-concepts.md) → [Glossary](reference/glossary.md) |
| **Evaluating it** | Decide whether it fits your organisation | [What is Prism-RAG?](getting-started/what-is-prism-rag.md) → [What works today](current-status.md) → [System overview](architecture/system-overview.md) → [Decisions](architecture/decisions.md) → [FAQ](reference/faq.md) |
| **A knowledge engineer** | Load documents and tune how they are parsed, chunked and searched | [Core concepts](getting-started/core-concepts.md) → [Datasets and documents](guide/datasets-and-documents.md) → [Parsing and chunking](guide/parsing-and-chunking.md) → [Retrieval and search](guide/retrieval-and-search.md) |
| **An assistant builder** | Build chat assistants and agent workflows without code | [Chat assistants](guide/chat-assistants.md) → [Agents and workflows](guide/agents-and-workflows.md) → [Tools, MCP and sandbox](guide/tools-mcp-and-sandbox.md) |
| **An application developer** | Call it from your own software | [Run it locally](getting-started/run-locally.md) → [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) → [Quick-start samples](samples/README.md) → [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **A plugin author** | Add a model provider, store, parser, connector, tool or node | [Extending Prism-RAG](extending/README.md) → [Port reference](extending/port-reference.md) → [Writing a plugin](extending/writing-a-plugin.md) → [Conformance kits](extending/conformance-kits.md) |
| **An operator** | Deploy, configure, secure and monitor it | [Operating Prism-RAG](operate/README.md) → [Deployment profiles](operate/deployment-profiles.md) → [Deploying Prism-RAG](deploy/README.md) → [Configuration](operate/configuration.md) → [Security hardening](operate/security-hardening.md) → [Backup and restore](operate/backup-and-restore.md) → [Upgrade](deploy/upgrade.md) |
| **Assessing compliance** | Show an auditor or a data-protection officer what the product does and the proof of it | [Compliance evidence pack](compliance/evidence-pack.md) → [Controls mapping](compliance/controls-mapping.md) → [Data-flow inventory](operate/data-flow-inventory.md) → [Security hardening](operate/security-hardening.md) |
| **Planning the suite** | See how Prism-RAG and Prism Workflow fit together, and what the suite offers | [The Prism AI Suite](Prism-AI/README.md) → [Suite architecture](Prism-AI/suite-architecture.md) → [The offering](Prism-AI/offering.md) → [Prism Workflow as the workflow host](Prism-AI/prism-workflow-as-workflow-host.md) |
| **A contributor** | Build the source, run the tests, deliver a work package | [Run it locally](getting-started/run-locally.md) → [Contributing](contributing/README.md) → [Building and testing](contributing/building-and-testing.md) → [Specifications and work packages](contributing/specifications-and-work-packages.md) |

## The wiki at a glance

| Section | What it holds | Mostly for |
|---|---|---|
| [Getting started](getting-started/what-is-prism-rag.md) | The platform in plain language, the core ideas, and how to run the current build on your machine | Everyone |
| [User guide](guide/README.md) | Every feature from the user's point of view: what it is for, how to use it, and its settings | Knowledge engineers, assistant builders, administrators, developers |
| [Architecture](architecture/README.md) | How the platform is built and why: modules, hosts, data, pipelines, the AI runtime, security, decisions | Developers, architects, evaluators |
| [Extending](extending/README.md) | The plugin points: every port, how plugins are written, configured, loaded and certified | Plugin authors, integrators |
| [Operating](operate/README.md) | Configuration, deployment, database, monitoring, hardening, scaling, troubleshooting | Operators, administrators |
| [Compliance](compliance/evidence-pack.md) | The evidence pack of a release and the controls mapping to ISO/IEC 27001:2022, SOC 2 and the GDPR | Auditors, data-protection officers, security teams |
| [Deploying](deploy/README.md) | The images, the Docker Compose and Kubernetes deployments, air-gapped sites, TLS, sizing and upgrades | Operators |
| [Contributing](contributing/README.md) | Repository layout, the build, tests and quality gates, conventions, how the plan is executed | Contributors |
| [Prism AI Suite](Prism-AI/README.md) | Prism-RAG and Prism Workflow together: the suite's architecture, its offering, and Prism Workflow as Prism-RAG's workflow host | Evaluators, architects, decision-makers |
| Reference | [Glossary](reference/glossary.md), [FAQ](reference/faq.md), the [node reference](reference/nodes.md), the [configuration options](reference/options.md) and [accessibility and languages](reference/accessibility.md) | Everyone; the node reference for whoever builds agents and pipelines, the options for operators |
| [What works today](current-status.md) | What is built, what is next, and how to check progress yourself | Everyone |

### Every page

<details>
<summary>Show the full page list</summary>

- **Getting started**: [What is Prism-RAG?](getting-started/what-is-prism-rag.md) · [Core concepts](getting-started/core-concepts.md) · [Run it locally](getting-started/run-locally.md)
- **User guide**: [Index](guide/README.md) · [Workspaces and accounts](guide/workspaces-and-accounts.md) · [Model providers](guide/model-providers.md) · [Datasets and documents](guide/datasets-and-documents.md) · [Parsing and chunking](guide/parsing-and-chunking.md) · [Enrichment and knowledge compilation](guide/enrichment-and-knowledge-compilation.md) · [Retrieval and search](guide/retrieval-and-search.md) · [Chat assistants](guide/chat-assistants.md) · [Agents and workflows](guide/agents-and-workflows.md) · [Tools, MCP and sandbox](guide/tools-mcp-and-sandbox.md) · [Memory](guide/memory.md) · [Data sources and channels](guide/data-sources-and-channels.md) · [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) · [Administration](guide/administration.md)
- **Architecture**: [Index](architecture/README.md) · [System overview](architecture/system-overview.md) · [Domain and data](architecture/domain-and-data.md) · [Ingestion pipeline](architecture/ingestion-pipeline.md) · [Retrieval pipeline](architecture/retrieval-pipeline.md) · [AI runtime](architecture/ai-runtime.md) · [Security model](architecture/security-model.md) · [Decisions](architecture/decisions.md)
- **Extending**: [Index](extending/README.md) · [Port reference](extending/port-reference.md) · [Writing a plugin](extending/writing-a-plugin.md) · [Configuration and loading](extending/configuration-and-loading.md) · [Conformance kits](extending/conformance-kits.md) · [Agent tools, nodes and context providers](extending/agent-tools-nodes-and-context-providers.md)
- **Operating**: [Index](operate/README.md) · [Configuration](operate/configuration.md) · [Deployment profiles](operate/deployment-profiles.md) · [Database and migrations](operate/database-and-migrations.md) · [Backup and restore](operate/backup-and-restore.md) · [Monitoring and health](operate/monitoring-and-health.md) · [Security hardening](operate/security-hardening.md) · [Scaling and resilience](operate/scaling-and-resilience.md) · [Troubleshooting](operate/troubleshooting.md) · [Migrating a deployment of the reference implementation](operate/migration.md)
- **Compliance**: [Evidence pack](compliance/evidence-pack.md) · [Controls mapping](compliance/controls-mapping.md)
- **Deploying**: [Index](deploy/README.md) · [Images](deploy/images.md) · [Minimal profile](deploy/minimal.md) · [Standard profile](deploy/standard.md) · [Kubernetes](deploy/kubernetes.md) · [Air-gapped](deploy/air-gapped.md) · [TLS and reverse proxy](deploy/tls-and-reverse-proxy.md) · [Sizing](deploy/sizing.md) · [Upgrade](deploy/upgrade.md)
- **Contributing**: [Index](contributing/README.md) · [Repository layout](contributing/repository-layout.md) · [Building and testing](contributing/building-and-testing.md) · [Quality gates](contributing/quality-gates.md) · [Specifications and work packages](contributing/specifications-and-work-packages.md) · [Coding conventions](contributing/coding-conventions.md) · [Adding a language](contributing/adding-a-language.md) · [Writing these docs](contributing/writing-docs.md)
- **Prism AI Suite**: [Index](Prism-AI/README.md) · [Suite architecture](Prism-AI/suite-architecture.md) · [The offering](Prism-AI/offering.md) · [Prism Workflow as Prism-RAG's workflow host](Prism-AI/prism-workflow-as-workflow-host.md)
- **Reference**: [Glossary](reference/glossary.md) · [FAQ](reference/faq.md) · [Node reference](reference/nodes.md) · [Configuration options](reference/options.md) · [Accessibility and languages](reference/accessibility.md)

</details>

## How to read a page

Every page starts with two markers:

- **Level** shows who the page is pitched at. *Beginner* material needs no background. *Intermediate* assumes you know the [core concepts](getting-started/core-concepts.md). *Advanced* assumes you know .NET or the platform's internals. Most pages climb from beginner to advanced as you read down: an **In short** section first, then the ideas, then tasks, then exact reference detail.
- **Status** tells you whether you can use the feature today:

| Status | Meaning |
|---|---|
| **Available now** | Built, tested and on `master`. The instructions work against the current source. |
| **Partly available** | Some of the page works today; the page says which part. |
| **Designed — arrives with WP-x.y (release Rn)** | Fully specified but not built yet. The page describes the designed behaviour so you can plan around it. Commands and samples on such pages show the designed shape and will not work yet. |

`WP-x.y` is a *work package*, one unit of the build plan. *Rn* is the release that ships it (R1 is the first). Both are explained in [What works today](current-status.md).

## The specifications behind this wiki

This wiki explains the platform. It does not replace the specifications, which sit at the root of the repository and are the authority when the two disagree:

| Folder | Says | Start with |
|---|---|---|
| [`product/`](../../product/README.md) | *What* the product does and how well: functional requirements (`FR-…`), non-functional requirements (`NFR-…`), journeys, API surface, roadmap | [Vision and scope](../../product/01-vision-and-scope.md) |
| [`design/`](../../design/README.md) | *How* it is built and why: architecture, ports, AI runtime, pipelines, security, decisions (`ADR-…`), tests | [Architecture overview](../../design/01-architecture-overview.md) |
| [`implementation/`](../../implementation/README.md) | The build order: work packages (`WP-…`) with their code, tests and checks, and the live [status tracker](../../implementation/STATUS.md) | [Implementation plan](../../implementation/README.md) |

Pages link to the exact requirement, decision or work package they rely on, so you can always check the source.

## Licence

Prism-RAG is licensed under the [Apache License 2.0](../../LICENSE). Third-party components and their licences are listed in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
