# <img src="Prism-RAG/assets/icon.png" alt="" width="40" height="40" align="top"/> Prism-RAG

Prism-RAG is the **context and knowledge layer** of the Prism AI suite: the .NET backend on which retrieval-augmented generation, GraphRAG, corrective RAG and agentic RAG are built. It gets an organisation's content in from uploads and connected sources, understands it under versioned **templates** that name **skills** and supporting **functions**, and serves what it knows as ranked passages with their positions, as a graph of entities and communities, as memory, or as an answer that cites its sources.

It is a backend and nothing more: an API under `/rag/v1`, an MCP server, clients for .NET, TypeScript and Python, a command-line tool, and an embeddable server package for ASP.NET Core hosts. It has no screen, no agent, no workflow, no model gateway and no user accounts. Every model comes from **Prism Gateway**; people work with it through **Prism AI Studio**; **Prism-Agents** and **Prism AI Workflow** call it for evidence. PostgreSQL is its only mandatory dependency.

## Status

**Pre-release (2026-12-30).** Nothing of Prism-RAG has been released, and nothing of the suite. The sources carry version 1.0.0 and the repository has a tag `v1.0.0`; both name the version being prepared, and neither is a release.

Prism-RAG was first built as a full knowledge-and-agent platform, with its own web client, accounts and agents. Before anything was released, the owner decided that it is the suite's context layer and that its experience belongs to Prism AI Studio. The change is made in the code: the plan that made it has 58 work packages in eight phases, C0 to C7, and all 58 are done (the fixed point, the seams, models through Prism Gateway, the carve-out of what left, templates with skills and functions, the retrieval strategies and answers, access by identity-provider subjects and groups, the server package, one baseline, deployment assets, the requirement suites, documents, and the preparation of release 1.0). The first release of Prism-RAG will be the context layer; the release itself, publishing the packages and the images, waits on the owner. [Implementation status](design/implementation/STATUS.md) shows where each package stands, every deviation from the plan and what is still open.

| Folder | Holds | Start with |
|---|---|---|
| [`design/`](design/README.md) | The design set: system requirements, architecture, design, low-level design, the implementation plan and its status | [Design set](design/README.md) |
| [`Prism-RAG/`](Prism-RAG/) | The code: the .NET solution, the clients, the build scripts, the deployment assets and the documentation | [Documentation](Prism-RAG/docs/README.md) |

The platform as first built is not released; it is kept under the tag `prism-rag-platform-fixed-point`. Its own as-built documents (`product/`, `design/`, `implementation/` of the platform) were removed when the design set moved into the product, and remain at that tag.

## What it does

| Capability | In short |
|---|---|
| **Ingestion** | Uploads (resumable), URL import and connectors (S3, Azure Blob, Google Cloud Storage, WebDAV, sitemaps, RSS, REST, SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub); layout-aware PDF, OCR, Office, web, e-mail, images and audio; idempotent stages keyed by their inputs; atomic index generations |
| **Templates** | Six kinds, versioned, inherited, validated and tried before publication: ingestion, extraction, compilation, retrieval, ontology (a domain's entity and relation types) and profile (a whole RAG architecture with parameters) |
| **Skills and functions** | Instructions a model follows, as versioned folders; deterministic functions that clean a model's output or that it may call |
| **Compiled knowledge** | Summary trees with claims, page indexes, timelines, wikis, a skills directory, and the graph of entities and relations with community reports |
| **Retrieval** | One pipeline (hybrid keyword and vector search, fusion, reranking, metadata filters, expansion) under five strategies: `hybrid`, `corrective`, `graph`, `agentic` (run by a host's agent) and `sql` |
| **Answers** | Cited answers, streamed or whole, with an optional answer check; attribution of a caller's own text; nothing of a question stored |
| **Tools and MCP** | Grep, keyword-only and meaning-only search, reading chunks, metadata search, navigation and graph neighbours, as routes and as MCP tools beside retrieval, answers, memory and skills |
| **Memory** | Messages and extracted items, searchable by end user, agent and session; forgetting an end user across a tenant |
| **Access** | Tenants isolated in the application, the database and the search store; callers as identity-provider subjects and groups with `rag.*` permissions, or `prk_` API keys; grants; document access lists from the sources, applied on every path |
| **Embedding** | `AddPrismRag`, `UsePrismRag`, `MapPrismRag(groups, policy)`, `MapPrismRagMcp`, with the host's authoriser, directory, audit sink, agentic retriever and script runner |

## Building

The code needs the .NET SDK 11.0.100 (a later feature band will do), Node.js 22 or later and PowerShell 7; Docker for the component tests, the images and the Python client. Prism Gateway's packages come from the suite's own feed (`Prism-RAG/build/gateway-feed.ps1`). Run the build from the `Prism-RAG/` folder:

```powershell
cd Prism-RAG
./build.ps1                      # lists every target
./build.ps1 restore              # NuGet packages, npm packages and local tools, exactly as locked
./build.ps1 verify               # formatting, lint, build with warnings as errors, and the contract checks
./build.ps1 test-unit            # .NET unit tests with coverage, then the TypeScript client's tests
./build.ps1 test-component       # component tests, with PostgreSQL in containers
./build.ps1 openapi-check        # the API description against openapi/v1.json, and the clients generated from it
./build.ps1 api-reference        # docs/reference/api.md from the description and the MCP tools (-Check verifies it)
./build.ps1 docs-build           # the documentation site, failing on a link that resolves to nothing
./build.ps1 images               # the container images of the Compose profiles
./build.ps1 pack                 # the NuGet packages, the CLI tool and the npm package
```

Nothing is released yet, so running Prism-RAG starts with building its images from this source: the [quick start](Prism-RAG/docs/quickstart.md) goes from there to a first cited answer from your own document with `curl`, the .NET client and the TypeScript client. [Run it locally](Prism-RAG/docs/getting-started/run-locally.md) runs the hosts from the source, and [Embedding Prism-RAG in a host](Prism-RAG/docs/guide/embedding-in-a-host.md) carries it inside your own application.

## Where to start

| If you are | Read |
|---|---|
| Trying it | The [quick start](Prism-RAG/docs/quickstart.md) |
| Evaluating it | [What is Prism-RAG?](Prism-RAG/docs/getting-started/what-is-prism-rag.md), the [architecture](design/architecture/prism-rag-architecture.md) and the [system requirements](design/product/requirements/system-requirements.md) |
| Building on it | [APIs, clients and the CLI](Prism-RAG/docs/guide/apis-sdks-and-cli.md), [Templates and skills](Prism-RAG/docs/guide/templates-and-skills.md), [Retrieval strategies](Prism-RAG/docs/guide/retrieval-strategies.md) and the [API and MCP reference](Prism-RAG/docs/reference/api.md) |
| Writing a plugin | [Extending Prism-RAG](Prism-RAG/docs/extending/README.md) |
| Operating it | [Operating Prism-RAG](Prism-RAG/docs/operate/README.md) |
| Working on it | The [implementation plan](design/implementation/README.md) and its [status](design/implementation/STATUS.md), then [Contributing](Prism-RAG/docs/contributing/README.md) |

## The design in brief

- **One pipeline in, one pipeline out.** Content enters through one line of idempotent stages; every question leaves through one retrieval pipeline, whatever strategy drives it, so access, generations and scores are the same on every path.
- **Templates are the configuration.** How content is ingested, what is extracted, what is compiled and how it is retrieved are declarative documents with stable identities; architectures and domains are data, as profiles and ontologies.
- **The host supplies the surroundings.** Models come from Prism Gateway. Identity, audit, agentic retrieval and a sandbox for skills' scripts are host interfaces with defaults. No Prism-RAG package references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow; an architecture test holds it.
- **Nine modules, role-selectable hosts.** Knowledge, Connectors, Templates, Ingestion, Compilation, Retrieval, Memory, Access and Platform, with an acyclic module graph; an API host, workers, a supervised parser host for native code and a migrator.
- **Everything external is a port.** Search stores, blob stores, queues, secrets, parsers, chunkers, enrichers, compilers, functions, strategies and connectors are plugins with conformance kits.
- **PostgreSQL is enough.** It is the relational store, the default search store (`pgvector` and full text) and the default queue; specialised stores and brokers are plugins.
- **Bounded and checkable.** Every model-driven step has limits; positions travel from the parser to the citation.

## Identifiers

| Prefix | Meaning | Defined in |
|---|---|---|
| `RAG-…` | System requirements | [`design/product/requirements`](design/product/requirements/system-requirements.md) |
| `ADR-Rnn` | Architecture decisions of the context layer | [`design/design/10-architecture-decision-records.md`](design/design/10-architecture-decision-records.md) |
| `C<phase>.<n>` | Work packages of the plan | [`design/implementation`](design/implementation/README.md) |
| `TPL-nnn` | Template validation findings | [L04, the template engine](design/low-level-design/L04-template-engine.md) |
| `TCK-…` | Conformance kits of the ports | [`Prism-RAG/docs/extending/conformance-kits.md`](Prism-RAG/docs/extending/conformance-kits.md) |

## The reference implementation

The platform's functional scope was derived by analysing an existing open-source platform. Every document, code comment and commit message in this repository calls it "the reference implementation" and never names it. It is a behavioural reference only: its code is never copied, and `./build.ps1 provenance` checks the text this repository has in common with it against the matches reviewed in `Prism-RAG/build/provenance.json`.

## Licence

[Apache License 2.0](LICENSE). Mandatory dependencies are permissively licensed; copyleft or commercial dependencies are allowed only in optional plugins.
