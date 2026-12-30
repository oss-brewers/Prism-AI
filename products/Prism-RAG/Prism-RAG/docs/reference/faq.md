# Frequently asked questions

**Level:** Beginner → Intermediate · **Status:** Answers reflect Prism-RAG on 2026-12-30: every phase of the context-layer plan built (C0 to C7), release 1.0 prepared, and nothing released

## In short

Short answers to the questions people ask first about Prism-RAG as the context layer of the Prism AI suite, with links to the page that answers each in full.

## The product

### What is Prism-RAG now?

The context and knowledge layer of the Prism AI suite: a backend that gets an organisation's content in (connectors, parsing, chunking, enrichment, extraction, compilation), understands it under templates, and serves it as ranked passages, a graph, memory or a cited answer. It has a REST API under `/rag/v1`, an MCP server and clients for .NET, TypeScript and Python, and no screen. See [What is Prism-RAG?](../getting-started/what-is-prism-rag.md).

### Where did the assistants, agents and chat go?

To the other components of the suite. Prism-RAG was built as a whole platform with a web client, assistants, agents, a canvas, channels, accounts and a model gateway; each of those now has an owner elsewhere. Prism AI Studio holds the experience (screens, assistants, chat, the canvas, channels); Prism-Agents runs agents; Prism Workflow runs durable workflows; Prism Gateway serves every model; users and sign-in are the deployment's identity provider's. What Prism-RAG keeps is what none of them has: knowledge. See [The Prism AI Suite](../Prism-AI/README.md).

### Can I use Prism-RAG without the rest of the suite?

Yes. With PostgreSQL and a model endpoint, reached through Prism Gateway's packages that Prism-RAG carries in process, every strategy but `agentic` works. Callers authenticate with tokens of your identity provider or with API keys. See the [Quick start](../quickstart.md).

### Can I use Prism-RAG in production today?

Not as a release yet: nothing of Prism-RAG is released. Everything up to the release is built: the migration baseline, the deployment assets and images, the requirement suites (every test tier ran on 2026-12-28) and these documents. Release 1.0 is prepared (C7.6): the sources carry version 1.0.0, Prism Gateway's packages included, the work is merged to `master`, and the repository has the tag `v1.0.0`. The version and the tag name what is being prepared; neither is a release. The release itself, publishing the packages and the images, waits on the owner, so you build the images from the source. The load tier's latency gates are still to be measured on the reference deployment. See [What works today](../current-status.md); the [status file](../../../design/implementation/STATUS.md) says where each work package stands.

### What licence is it under?

The [Apache License 2.0](../../../LICENSE). Every mandatory dependency carries a permissive licence; copyleft or commercial dependencies are allowed only in optional plugins, which declare their licence in their manifest. [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) lists every third-party package, regenerated from the lock files by `./build.ps1 notices`.

### What does it cost to run?

The software is free. You pay for your infrastructure and for the model endpoints you connect. Model usage and cost are recorded by Prism Gateway, by tenant and by feature (such as `answers.generate` or `retrieval.grade`), so that you can see what ingestion, extraction and each strategy cost.

## Models and data

### Which language models can I use?

Any model Prism Gateway can reach: OpenAI, Ollama, any OpenAI-compatible server and the other providers the gateway ships, and the rerank APIs of Cohere, Jina and Voyage through the `rerank.http` provider. Prism-RAG names models by target (`route:<name>`, `default:<kind>`, `connection/model`) and the gateway resolves them for the tenant. See [Models through Prism Gateway](../guide/models-through-prism-gateway.md).

### Can I run it entirely on my own hardware, without internet access?

Yes, with local model endpoints such as Ollama or vLLM behind Prism Gateway, and the layout-analysis models installed from an offline bundle. See [Air-gapped deployment](../deploy/air-gapped.md).

### Do I need a GPU?

No. The layout and OCR models run on the CPU by default. Your language model may need a GPU if you host it yourself, but that runs outside Prism-RAG.

### Where does my data go?

It stays in your deployment: your database, your blob store and your search store. It leaves only when Prism-RAG calls a service you configured: a model through Prism Gateway, a remote parser, a web search provider, a connector's source or a webhook. Every outbound call passes a guard that refuses private and metadata addresses unless allowed. Credentials are kept by reference in the secret store and never written to logs; no span, log or metric holds a question, a passage or an answer. See [Data-flow inventory](../operate/data-flow-inventory.md).

### Which databases are supported?

**PostgreSQL** (version 16 or later, with `pgvector`) is the only mandatory dependency. It serves as the relational store, the default search store, the default queue and the leases. See [Database and migrations](../operate/database-and-migrations.md).

### Which search stores are supported?

PostgreSQL by default; Qdrant, Elasticsearch, OpenSearch, Azure AI Search and a bridge to `Microsoft.Extensions.VectorData` connectors as plugins. All pass the same conformance kit, so switching stores does not change behaviour; `prism-rag admin search migrate` moves an index. See [Port reference](../extending/port-reference.md).

### How big can it get?

About 5 million chunks at 1,024 dimensions on PostgreSQL before a specialised search store is advised; with one and the Scale profile, much more. See [Sizing](../deploy/sizing.md) and [Deployment profiles](../operate/deployment-profiles.md).

## Using it

### Do I have to write code?

No for configuration: templates, skills, ontologies and profiles are documents you write, test and publish through the API, the CLI (`prism-rag template …`) or Prism AI Studio's designers. Calling Prism-RAG from an application is a few lines with a client or plain HTTP. See [Templates and skills](../guide/templates-and-skills.md).

### Which kinds of RAG does it do?

Four strategies over one retrieval pipeline: `hybrid` (full text and vectors, the default), `corrective` (passages graded, the query corrected, an answer checked), `graph` (entities, relations and community reports), and `agentic` (a host's agent with the retrieval toolset). `sql` answers questions over table datasets. A profile applies a whole architecture to a dataset in one call. See [Retrieval strategies](../guide/retrieval-strategies.md).

### Can I call it from Python, JavaScript or an agent?

Yes. There are clients for .NET (`PrismAI.RAG.Client`), TypeScript (`@prismrag/client`) and Python, all generated from the published description; any HTTP client works with the [API reference](api.md). An agent can use the MCP server at `/mcp`. See [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md) and [Tools and the MCP server](../guide/tools-and-mcp.md).

### How do citations work?

Every passage carries its document, pages and positions from the parser, and a signed handle. The model is told to cite with markers; markers are validated against the sources given, uncited factual sentences can be attributed by similarity, and an optional check removes what the sources do not support. An answer you generated yourself can be attributed with `POST /rag/v1/citations:attribute`. See [Answers and citations](../guide/answers-and-citations.md).

### How are tenants kept apart?

Three times: in every query, by the database's row-level security, and by a tenant scope every search and blob call must carry. Within a tenant, grants decide who may use a dataset, and a document's access list decides who may read it, on every path. See [Access and API keys](../guide/access-and-api-keys.md).

### Can I put Prism-RAG inside my own application?

Yes. The server package registers it in any ASP.NET Core host with `AddPrismRag`, maps the route groups you want behind your own policy with `MapPrismRag`, and takes your authoriser, directory, audit sink and agentic retriever. See [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md).

## Extending it

### What can I replace or add with a plugin?

Search stores, blob stores, queues, secret stores, caches, parsers, layout analysers, chunkers, enrichers, compilers, supporting functions, retrieval strategies, connectors, web search providers and content scanners. See [Extending Prism-RAG](../extending/README.md).

### Do I have to rebuild Prism-RAG to add a plugin?

No. A plugin can be compiled in, or loaded from a folder at start-up when dynamic loading is switched on and its assembly's hash is on the allow-list. See [Configuration and loading](../extending/configuration-and-loading.md).

### How do I know my plugin is correct?

Derive the conformance kit of its port in your test project and run it: the plugin is finished when every case passes or is skipped for a capability it does not declare. See [Conformance kits](../extending/conformance-kits.md).

## Architecture

### Why a single application instead of microservices?

A modular monolith keeps one build, one deployment unit and in-process calls. Its nine modules have boundaries that the architecture tests enforce, and the same build runs as separate API, worker and parser processes when you need to scale them apart. See [Architecture](../architecture/README.md).

### Why is there no workflow engine for ingestion?

Each stage of ingestion is idempotent and keyed by its inputs, and its result is stored. A lost worker's job is delivered again and continues at the first stage without a result. The stored results already hold everything a checkpoint would, so durability is a queue, a lease and that rule.

### Why does native code run in a separate process?

PDF rendering and ONNX inference use native libraries that can crash or leak memory. Running them in a supervised child process (`PrismRag.ParserHost`) means a fault restarts that process, not the worker.

### Which operating systems are supported?

Linux x64 and arm64 for servers, in containers. Windows is supported for development. The pipeline runs on Linux.

## Contributing

### How do I start contributing?

Read [Contributing](../contributing/README.md), get the build running with [Run it locally](../getting-started/run-locally.md), and pick a work package whose dependencies are done in the [status file](../../../design/implementation/STATUS.md). See [Specifications and work packages](../contributing/specifications-and-work-packages.md).

### Where are the requirements and design decisions?

In `products/Prism-RAG/design`: the [requirements](../../../design/product/requirements/system-requirements.md), the [architecture](../../../design/architecture/prism-rag-architecture.md), the [design](../../../design/design/README.md) with its decision records, the [low-level design](../../../design/low-level-design/README.md) and the [implementation plan](../../../design/implementation/README.md). When these guides and the design disagree, the design is right. Please report the difference.

## Related

- [Glossary](glossary.md)
- [What is Prism-RAG?](../getting-started/what-is-prism-rag.md)
