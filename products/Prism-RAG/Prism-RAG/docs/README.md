# Prism-RAG documentation

Prism-RAG is the context and knowledge layer of the Prism AI suite: a .NET backend that gets an organisation's content in, understands it under versioned templates that name skills and supporting functions, and serves what it knows as ranked passages, as a graph, as memory, or as an answer that cites its sources. It has an API under `/rag/v1`, an MCP server and clients, and no screen; every model comes from Prism Gateway, and PostgreSQL is the only thing you must provide. It runs on its own, or inside a host of your own as an embeddable server package.

> **Project status.** Prism-RAG was re-scoped from a full knowledge-and-agent platform into the suite's context layer. The re-scope was decided before anything was released, and nothing is released yet. All 58 work packages of that plan are built (2026-12-30), among them one schema baseline, the index schema on every search provider, deployment assets and images, the requirement suites (every test tier ran on 2026-12-28) and these documents. Release 1.0 is prepared: the sources carry version 1.0.0 and the repository has the tag `v1.0.0`, which name the version being prepared; the release itself waits on the owner. Assistants, agents, chat, accounts, model management and workflows left for the components that own them now. See [What works today](current-status.md).

## Start here

| You are… | You want to… | Read, in order |
|---|---|---|
| **Trying it** | A first cited answer from your own document | [Quick start](quickstart.md) |
| **New to all of this** | Understand what Prism-RAG is and what "RAG" means | [What is Prism-RAG?](getting-started/what-is-prism-rag.md) → [Core concepts](getting-started/core-concepts.md) → [Glossary](reference/glossary.md) |
| **Evaluating it** | Decide whether it fits | [What is Prism-RAG?](getting-started/what-is-prism-rag.md) → [What works today](current-status.md) → [System overview](architecture/system-overview.md) → [Decisions](architecture/decisions.md) → [FAQ](reference/faq.md) |
| **A knowledge engineer** | Load content and shape how it is read, extracted and found | [Core concepts](getting-started/core-concepts.md) → [Datasets and documents](guide/datasets-and-documents.md) → [Templates and skills](guide/templates-and-skills.md) → [Retrieval strategies](guide/retrieval-strategies.md) |
| **Choosing a form of RAG** | Pick the RAG architecture and profile that fit your content and questions | [RAG architectures and profiles](guide/templates-and-skills.md#profiles-and-rag-architectures) → [Retrieval strategies](guide/retrieval-strategies.md) |
| **An application developer** | Call it from your own software | [Quick start](quickstart.md) → [APIs, clients and the CLI](guide/apis-sdks-and-cli.md) → [Answers and citations](guide/answers-and-citations.md) → [API and MCP reference](reference/api.md) |
| **Building a user interface** | Put your own screens over Prism-RAG, which has none | [Building a UI over Prism-RAG](guide/apis-sdks-and-cli.md#building-a-ui-over-prism-rag) → [Answers and citations](guide/answers-and-citations.md) → [Access and API keys](guide/access-and-api-keys.md) |
| **Building on it in .NET** | Carry it inside your own ASP.NET Core host | [Embedding Prism-RAG in a host](guide/embedding-in-a-host.md) → [Host interfaces](extending/host-interfaces.md) → [Access and API keys](guide/access-and-api-keys.md) |
| **Writing an agent** | Let an agent search, read and remember | [Tools and the MCP server](guide/tools-and-mcp.md) → [Memory](guide/memory.md) → [Retrieval strategies](guide/retrieval-strategies.md#agentic) |
| **A plugin author** | Add a parser, store, connector, function or strategy | [Extending Prism-RAG](extending/README.md) → [Port reference](extending/port-reference.md) → [Writing a plugin](extending/writing-a-plugin.md) → [Conformance kits](extending/conformance-kits.md) |
| **An operator** | Deploy, configure, secure and monitor it | [Operating Prism-RAG](operate/README.md) → [Deployment profiles](operate/deployment-profiles.md) → [Deploying Prism-RAG](deploy/README.md) → [Configuration](operate/configuration.md) → [Security hardening](operate/security-hardening.md) → [Backup and restore](operate/backup-and-restore.md) |
| **Assessing compliance** | Show an auditor what the product does and the proof of it | [Compliance evidence pack](compliance/evidence-pack.md) → [Controls mapping](compliance/controls-mapping.md) → [Data-flow inventory](operate/data-flow-inventory.md) |
| **Planning the suite** | See how Prism-RAG fits with the other four components | [The Prism AI Suite](Prism-AI/README.md) → [Suite architecture](Prism-AI/suite-architecture.md) → [The offering](Prism-AI/offering.md) |
| **A contributor** | Build the source, run the tests, deliver a work package | [Run it locally](getting-started/run-locally.md) → [Contributing](contributing/README.md) → [Building and testing](contributing/building-and-testing.md) → [Specifications and work packages](contributing/specifications-and-work-packages.md) |

## The documentation at a glance

| Section | What it holds | Mostly for |
|---|---|---|
| [Getting started](getting-started/what-is-prism-rag.md) | Prism-RAG in plain language, the core ideas, running it from the source | Everyone |
| [User guide](guide/README.md) | Every feature: datasets, templates and skills, retrieval and strategies, answers, tools and MCP, memory, sources, access, models, the clients, embedding, administration | Knowledge engineers, developers, administrators |
| [Architecture](architecture/README.md) | How it is built and why: modules, hosts, data, the two pipelines, models and strategies, security, decisions | Developers, architects, evaluators |
| [Extending](extending/README.md) | The ports and host interfaces, and how plugins are written, configured, loaded and certified | Plugin authors, integrators |
| [Operating](operate/README.md) and [Deploying](deploy/README.md) | Configuration, profiles, database, monitoring, hardening, scaling, troubleshooting; images, Compose, Kubernetes, air-gapped sites, TLS, sizing, upgrades | Operators |
| [Compliance](compliance/evidence-pack.md) | The evidence pack of a release and the controls mapping | Auditors, data-protection officers |
| [Contributing](contributing/README.md) | Repository layout, the build, tests and quality gates, conventions, how the plan is executed | Contributors |
| [Prism AI Suite](Prism-AI/README.md) | The five components and where Prism-RAG sits among them | Evaluators, architects |
| Reference | The [API and MCP reference](reference/api.md) (generated), the [configuration options](reference/options.md) (generated), the [glossary](reference/glossary.md), the [FAQ](reference/faq.md), [accessibility and languages](reference/accessibility.md) | Everyone |
| [What works today](current-status.md) | What is built, what is next, and how to check progress | Everyone |

### Every page

<details>
<summary>Show the full page list</summary>

- **Getting started**: [What is Prism-RAG?](getting-started/what-is-prism-rag.md) · [Core concepts](getting-started/core-concepts.md) · [Quick start](quickstart.md) · [Run it locally](getting-started/run-locally.md) · [Quick-start samples](samples/README.md)
- **User guide**: [Index](guide/README.md) · [Datasets and documents](guide/datasets-and-documents.md) · [Templates and skills](guide/templates-and-skills.md) · [Parsing and chunking](guide/parsing-and-chunking.md) · [Enrichment and knowledge compilation](guide/enrichment-and-knowledge-compilation.md) · [Retrieval and search](guide/retrieval-and-search.md) · [Retrieval strategies](guide/retrieval-strategies.md) · [Answers and citations](guide/answers-and-citations.md) · [Tools and the MCP server](guide/tools-and-mcp.md) · [Memory](guide/memory.md) · [Data sources](guide/data-sources.md) · [Access and API keys](guide/access-and-api-keys.md) · [Models through Prism Gateway](guide/models-through-prism-gateway.md) · [APIs, clients and the CLI](guide/apis-sdks-and-cli.md) · [Embedding Prism-RAG in a host](guide/embedding-in-a-host.md) · [Administration](guide/administration.md)
- **Architecture**: [Index](architecture/README.md) · [System overview](architecture/system-overview.md) · [Domain and data](architecture/domain-and-data.md) · [Ingestion pipeline](architecture/ingestion-pipeline.md) · [Retrieval pipeline](architecture/retrieval-pipeline.md) · [Models and strategies](architecture/models-and-strategies.md) · [Security model](architecture/security-model.md) · [Threat model review](architecture/threat-model-review.md) · [Decisions](architecture/decisions.md)
- **Extending**: [Index](extending/README.md) · [Port reference](extending/port-reference.md) · [Writing a plugin](extending/writing-a-plugin.md) · [Configuration and loading](extending/configuration-and-loading.md) · [Conformance kits](extending/conformance-kits.md) · [Host interfaces](extending/host-interfaces.md)
- **Operating**: [Index](operate/README.md) · [Configuration](operate/configuration.md) · [Deployment profiles](operate/deployment-profiles.md) · [Database and migrations](operate/database-and-migrations.md) · [Backup and restore](operate/backup-and-restore.md) · [Monitoring and health](operate/monitoring-and-health.md) · [Telemetry](operate/telemetry.md) · [Security hardening](operate/security-hardening.md) · [Scaling and resilience](operate/scaling-and-resilience.md) · [Performance](operate/performance.md) · [Scale validation](operate/scale-validation.md) · [Search tuning](operate/search-tuning.md) · [Penetration test](operate/penetration-test.md) · [Data-flow inventory](operate/data-flow-inventory.md) · [Troubleshooting](operate/troubleshooting.md)
- **Deploying**: [Index](deploy/README.md) · [Images](deploy/images.md) · [Minimal profile](deploy/minimal.md) · [Standard profile](deploy/standard.md) · [Kubernetes](deploy/kubernetes.md) · [Air-gapped](deploy/air-gapped.md) · [TLS and reverse proxy](deploy/tls-and-reverse-proxy.md) · [Sizing](deploy/sizing.md) · [Upgrade](deploy/upgrade.md)
- **Compliance**: [Evidence pack](compliance/evidence-pack.md) · [Controls mapping](compliance/controls-mapping.md)
- **Contributing**: [Index](contributing/README.md) · [Repository layout](contributing/repository-layout.md) · [Building and testing](contributing/building-and-testing.md) · [Quality gates](contributing/quality-gates.md) · [Specifications and work packages](contributing/specifications-and-work-packages.md) · [Coding conventions](contributing/coding-conventions.md) · [Adding a language](contributing/adding-a-language.md) · [Writing these docs](contributing/writing-docs.md)
- **Prism AI Suite**: [Index](Prism-AI/README.md) · [Suite architecture](Prism-AI/suite-architecture.md) · [The offering](Prism-AI/offering.md)
- **Reference**: [API and MCP reference](reference/api.md) · [Configuration options](reference/options.md) · [Glossary](reference/glossary.md) · [FAQ](reference/faq.md) · [Accessibility and languages](reference/accessibility.md)

</details>

## How to read a page

Every page starts with two markers:

- **Level** shows who the page is pitched at. *Beginner* material needs no background; *Intermediate* assumes the [core concepts](getting-started/core-concepts.md); *Advanced* assumes .NET or Prism-RAG's internals. Most pages climb from an **In short** section to exact reference detail.
- **Status** says what is built and what is not yet verified. Every work package is built, and every test tier, those that need PostgreSQL in Docker included, ran on 2026-12-28; release 1.0 is prepared (C7.6), and the release itself, publishing the packages and the images, remains. The work packages (C0.1 to C7.6) are recorded in the design set's [status](../../design/implementation/STATUS.md).

## The design behind these pages

These pages explain Prism-RAG. The design set in `products/Prism-RAG/design` is the authority when the two disagree:

| Document | Says |
|---|---|
| [Design set](../../design/README.md) | Where to start |
| [System requirements](../../design/product/requirements/system-requirements.md) | What the product does and how well (`RAG-…` requirements) |
| [Architecture](../../design/architecture/prism-rag-architecture.md) | The system view: modules, pipelines, deployment, trust, seams |
| [Design](../../design/design/README.md) and [low-level design](../../design/low-level-design/README.md) | What it is made of and why; contracts, schema, algorithms, wire formats |
| [Implementation plan](../../design/implementation/README.md) | The work packages C0 to C7, with the [status](../../design/implementation/STATUS.md) of each |

The platform's own as-built documents were removed when the design set moved into the product; they remain at the tag `prism-rag-platform-fixed-point`, and stay the reference for the parsers, chunkers and indexer, the retrieval pipeline's ranking and citation stages, and the plugin model.

## Licence

Prism-RAG is licensed under the [Apache License 2.0](../../LICENSE). Third-party components and their licences are listed in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
