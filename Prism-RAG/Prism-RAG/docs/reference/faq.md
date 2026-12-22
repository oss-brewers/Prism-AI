# Frequently asked questions

**Level:** Beginner → Intermediate · **Status:** Answers reflect the state on 2026-11-26; see [What works today](../current-status.md) for the current picture

## In short

Short answers to the questions people ask first, grouped by topic, each with a link to the page that explains more. If your question is about whether something works *today*, the answer is almost always on [What works today](../current-status.md).

## The project

### Can I use Prism-RAG in production today?

Not yet. The platform core is built: accounts, workspaces, API keys, administration, the plugin system, the hosts, the CLI and the web shell. Models, documents, retrieval and chat are not, so it cannot answer questions yet. The first release that can (R1) needs Phases 2 to 4. See [What works today](../current-status.md).

### When will a feature be ready?

The plan gives an order and an effort estimate, not dates. Each feature belongs to a work package and a release. [`implementation/STATUS.md`](../../../implementation/STATUS.md) shows where every work package stands, and every wiki page names the work package that delivers what it describes.

### What licence is it under?

The [Apache License 2.0](../../../LICENSE). Every mandatory dependency must carry a permissive licence (MIT, Apache-2.0, BSD, PostgreSQL). Copyleft or commercial dependencies are allowed only in optional plugins, and the plugin must declare its licence in its manifest. [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) lists every third-party package, regenerated from the lock files by `./build.ps1 notices`.

### What does it cost to run?

The software is free. You pay for your infrastructure and for the model endpoints you connect. Prism-RAG ships no models and no API keys. Usage is metered per workspace so that you can see and control cost, but there is no built-in billing.

## Models and data

### Which language models can I use?

Any model you can reach over a supported protocol. Each protocol family is one plugin:

| Release | Model provider plugins |
|---|---|
| R1 | OpenAI, any OpenAI-compatible server (vLLM, LM Studio, many hosted APIs), Ollama |
| R2–R3 | Azure OpenAI, Anthropic, Google, Amazon Bedrock; a rerank plugin for HTTP rerank services |

You can write your own provider plugin for anything else. See [Model providers](../guide/model-providers.md) and [Port reference](../extending/port-reference.md).

### Can I run it entirely on my own hardware, without internet access?

That is a design goal (NFR-PORT-007): with local model endpoints, such as Ollama or vLLM, the platform runs with no internet access, and the layout-analysis models can be installed from an offline bundle. It becomes testable once the model gateway (R1) and the layout model pack (WP-5.2, R2) exist.

### Do I need a GPU?

No. The reference hardware for the performance targets has no GPU: an 8 vCPU worker with 16 GiB. The layout and OCR models run on the CPU by default, with GPU providers selectable by configuration. Your *language model* may need a GPU if you host it yourself, but that runs outside Prism-RAG.

### Where does my data go?

It stays in your deployment: your database, your blob store and your search store. It leaves only when the platform calls a service you configured: a model endpoint, a remote parser, a tool, a connector or a channel. Secrets such as model API keys are encrypted by the secret store and never written to logs. Telemetry follows a content policy that keeps message content out by default.

### Which databases are supported?

**PostgreSQL** is the only mandatory dependency (version 16 or later; development uses 17 with `pgvector`). It serves as the relational store, the default search store and the default queue. MySQL 8.4 is the second-tier relational store (WP-10.3): its migrations, the migrator and the workspace isolation exist, and the API host and the worker do not run on it yet (see [Database and migrations](../operate/database-and-migrations.md#mysql-the-relational-tier-2)). SQL Server is not offered, because its driver depends on a native library under Microsoft's own licence terms.

### Which search stores are supported?

PostgreSQL (`pgvector` plus full-text search) by default from R1. Qdrant follows in R2 (WP-5.13), and Elasticsearch and OpenSearch in R5 (WP-10.3). Azure AI Search and a generic bridge to `Microsoft.Extensions.VectorData` connectors are planned. All must pass the same conformance kit, so switching stores does not change behaviour. See [Port reference](../extending/port-reference.md).

### How big can it get?

The designed upper bounds are about 1 million chunks for the Minimal profile and about 5 million on PostgreSQL in the Standard profile. With a specialised search store and the Scale profile on Kubernetes, the bound is 100 million chunks. See [Deployment profiles](../operate/deployment-profiles.md).

## Using it

### Do I have to write code?

No, to use it. Datasets, assistants and agents are configured in the web client, and the agent canvas is visual. You write code only to call it from your own software (any language, over REST or the OpenAI-compatible API) or to extend it with plugins (C#).

### Can I call it from Python, JavaScript or an existing OpenAI client?

Yes, as designed. Everything is available over the versioned REST API, described by an OpenAPI document. Chat, models and embeddings will also be available through an **OpenAI-compatible API** under `/openai/v1` (WP-4.9, R1), so existing OpenAI client libraries and tools that speak that protocol can use Prism-RAG unchanged. A TypeScript client (`@prismrag/client`) and a .NET client (`PrismRag.Client`) exist today. See [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md).

### How do citations work?

When an assistant answers, each sentence that uses retrieved content is linked to the chunk that supports it. The API returns citations as structured data, and the web client shows them as markers: hover to read the passage, click to open the source page. When the content does not hold the answer, the assistant says so. See [Chat assistants](../guide/chat-assistants.md).

### Can people outside my organisation use an assistant?

Yes, once publishing arrives (R3). A published assistant, agent or search app can be embedded in a website with an **embed token**: signed, expiring, limited to that one item and to the origins you allow. It can also be bound to a chat platform through a channel (R4).

### How are workspaces kept apart?

Twice. The application scopes every query to the active workspace. Independently, PostgreSQL row-level security filters every workspace-owned table by the current workspace, so a mistake in one layer is caught by the other. An isolation test suite proves that no API can read or write across workspaces. See [Security model](../architecture/security-model.md).

## Extending it

### What can I replace or add with a plugin?

Nearly everything outside the core domain. That covers storage (search index, blob store, queue, event bus, leases, secrets, cache), model providers, parsers, layout analysers, chunkers, enrichers, knowledge compilers, text analysers, retrieval steps, fusion strategies, connectors, channels, web search, agent tools, canvas nodes, context providers, the code sandbox, the usage sink and the workflow host. See [Extending Prism-RAG](../extending/README.md).

### Do I have to rebuild Prism-RAG to add a plugin?

No. A plugin can be compiled into the hosts, or **loaded dynamically** from a folder at start-up. A dynamic plugin must be listed as enabled, and the SHA-256 hash of its assembly must be on the allow-list, so that nothing unvetted is loaded. See [Configuration and loading](../extending/configuration-and-loading.md).

### How do I know my plugin is correct?

Run its port's **conformance kit**, the same test suite the built-in plugins pass. The project template creates a test project that already derives the kit. The plugin is finished when every case passes, or is skipped because the plugin does not declare that capability. See [Conformance kits](../extending/conformance-kits.md).

## Architecture

### Why a single application instead of microservices?

A modular monolith keeps one build, one deployment unit and in-process calls. Its twelve modules have boundaries that the architecture tests enforce, and the same build runs as separate API, worker and parser processes when you need to scale them apart. See ADR-004 in [Decisions](../architecture/decisions.md).

### Why Microsoft Agent Framework rather than a home-grown engine?

Agents, ingestion pipelines and canvas workflows all compile to Agent Framework workflows with durable checkpoints. That gives one execution model, maintained upstream, and leaves the platform to focus on knowledge and retrieval. See ADR-002, ADR-009 and ADR-010 in [Decisions](../architecture/decisions.md).

### Why does native code run in a separate process?

PDF rendering and ONNX inference use native libraries that can crash or leak memory. Running them in a supervised child process (`PrismRag.ParserHost`) means a fault restarts that process, not the worker. See ADR-012 in [Decisions](../architecture/decisions.md).

### Which operating systems are supported?

Linux x64 and arm64 for servers, in containers. Windows is supported for development. The continuous-integration pipeline runs on Linux.

## Contributing

### How do I start contributing?

Read [Contributing](../contributing/README.md), get the build running with [Run it locally](../getting-started/run-locally.md), and pick a work package whose dependencies are done in [`implementation/STATUS.md`](../../../implementation/STATUS.md). Each work package lists the tests to write first, the code to write and the checks that prove it done. See [Specifications and work packages](../contributing/specifications-and-work-packages.md).

### Where are the requirements and design decisions?

At the root of the repository: [`product/`](../../../product/README.md) for requirements, [`design/`](../../../design/README.md) for the design and its decision records, [`implementation/`](../../../implementation/README.md) for the plan. When this wiki and the specifications disagree, the specifications are right. Please report the difference.

## Related

- [Glossary](glossary.md)
- [What works today](../current-status.md)
- [What is Prism-RAG?](../getting-started/what-is-prism-rag.md)
