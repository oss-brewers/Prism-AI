# Prism-RAG: Architecture

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. It describes Prism-RAG as the context and knowledge layer, which the [change document](../../design-changes/prism-rag-changes.md), draft 0.3, proposes and the owner has yet to decide |
| Date | 2026-12-24 |
| Satisfies | [System requirements](../product/requirements/system-requirements.md), draft 0.1 |
| Detail | [Design documents](../design/README.md) 01 to 11; [low-level technical design](../low-level-design/README.md) L01 to L11 |
| Rests on | The code in `products/Prism-RAG` as read on 2026-12-24, and its own design documents in `products/Prism-RAG/docs/design`, which describe the platform as built. Nothing was built or run |

## 1. Summary

Prism-RAG is the context and knowledge layer of the Prism AI suite. It turns an organisation's content into governed, searchable knowledge and serves it to whatever asks: as ranked passages, as a graph, as memory, or as an answer that cites its sources. It is a backend. It has an API, an MCP server and clients, and no screen.

It is what remains of a platform. Prism-RAG was built with a web client, a canvas, assistants, agents, channels, accounts, a model gateway, a run host and a sandbox. Each of those now has an owner elsewhere in the suite, and leaves. What stays is the part nothing else in the suite has: connectors, ingestion and document intelligence, compiled knowledge, retrieval with citations, and memory.

Three things hold the architecture together.

| Idea | What it means |
|---|---|
| **One pipeline in, one pipeline out** | Content enters through one line of idempotent stages. Every question leaves through one retrieval pipeline, whatever strategy drives it. Permissions, generations and scores are therefore the same on every path |
| **Templates are the configuration** | How a kind of content is ingested, what is extracted from it, what is compiled, and how it is retrieved are each a versioned declarative document. A template names the skills that guide a model and the functions that clean its output |
| **The host supplies the surroundings** | Models come from Prism Gateway. The caller's identity, the audit trail, agentic retrieval and a sandbox for skill scripts are interfaces that a host fills. The core depends on `Microsoft.Extensions.AI` and Prism Gateway's abstractions, and on nothing else of the suite |

## 2. Where it sits

```mermaid
flowchart TB
    STU["Prism AI Studio\ndesigns context layers, shows knowledge"]
    AG["Prism-Agents\nagents that use knowledge and memory"]
    WF["Prism AI Workflow\nprocesses that ask for evidence"]
    APP["Any application"]
    RAG["Prism-RAG\ncontext and knowledge layer"]
    GW["Prism Gateway\nchat · embedding · reranking models"]
    PG[("PostgreSQL")]
    SI[("Search store\nPostgreSQL by default")]
    BS[("Blob store")]
    SRC[("Sources\nstorage · wikis · mail · web")]

    STU -->|S14 · API| RAG
    AG -->|S2 · API, MCP, or in process| RAG
    WF -->|S5 · API| RAG
    APP -->|API, MCP| RAG
    RAG -->|S10 · in process| GW
    RAG --> PG & SI & BS
    RAG --> SRC
    AG -.->|supplies agentic retrieval\nand a script runner to the host| RAG
```

*Figure 1. Prism-RAG and what surrounds it. Seam numbers are the suite architecture's; S14 is Prism AI Studio's.*

| Neighbour | Direction | What crosses |
|---|---|---|
| Prism Gateway | Prism-RAG calls it | Every chat, embedding and reranking model, with the tenant, the feature and tags |
| Prism-Agents | Calls Prism-RAG | Retrieval and memory for an agent, as the user who asked. In a host that has both, Prism-Agents also fills two of Prism-RAG's host interfaces |
| Prism AI Workflow | Calls Prism-RAG | A step that needs cited evidence |
| Prism AI Studio | Calls Prism-RAG | Templates and skills at publication; management of datasets and sources; retrieval tests; citation attribution |
| Prism AI Workflow, as a host | None | Prism-RAG runs no workflow and needs no workflow host |

Prism-RAG depends on Prism Gateway and on nothing above it. Nothing in the suite is required to use it except Prism Gateway, which it carries.

## 3. Principles

1. **Knowledge only.** A feature belongs here if it is about content: getting it in, understanding it, finding it, remembering it. A feature about who signs in, how an agent loops, how a run waits or what a screen shows belongs elsewhere.
2. **Depend on contracts, not products.** Application code references ports. Only a composition root references a plugin. This is the platform's first principle, kept.
3. **The database is the source of truth.** Jobs, runs, backlogs and schedules live in PostgreSQL. Brokers and caches accelerate and never own state.
4. **Stages are idempotent and keyed by their inputs.** A stage that ran with the same inputs is found and skipped. Durability of ingestion is a queue, a lease and that rule, and not a workflow engine.
5. **Tenant scope is ambient and enforced three times.** In the query, in the database's row-level security, and in the scope every search and blob call must carry.
6. **Every answer can be checked.** Positions travel from the parser to the citation. A statement the sources do not support is found, and said.
7. **Templates configure; they do not program.** A template sets fixed stages. It has no branch and no loop. What needs a graph is drawn elsewhere and calls the API.
8. **A model is asked, never obeyed.** Content is data: an instruction inside a document is not followed. A function a model may call is deterministic and has no effect.
9. **Bounded by construction.** Every model-driven step has a limit on rounds, tokens and time, and reaching it returns what there is.
10. **Works alone.** With PostgreSQL and a model endpoint, and no other product of the suite, every strategy but the agentic one works.

## 4. Logical view

```mermaid
flowchart LR
    subgraph In["Getting content in"]
        CN[Connectors]
        UP[Uploads · URL import]
    end
    subgraph Know["Knowledge"]
        DS[Datasets · files · documents\ngenerations · chunks · access lists]
    end
    subgraph Proc["Understanding"]
        ING[Ingestion\nstage runner]
        CMP[Compilation\nartifacts · graph · communities]
    end
    subgraph Tpl["Procedure"]
        TM[Templates]
        SK[Skill library]
        FN[Function catalogue]
    end
    subgraph Out["Serving"]
        RET[Retrieval\npipeline · strategies · answers · citations]
        MEM[Memory]
        EVL[Evaluation]
    end
    subgraph Edge["Interfaces"]
        API[REST API]
        MCP[MCP server]
        CLI[Command line]
    end
    subgraph Cross["Cross-cutting"]
        ACC[Access]
        PLT[Platform:\nlimits · lifecycle · webhooks]
    end

    CN & UP --> DS --> ING --> CMP
    TM --> ING & CMP & RET & MEM
    SK & FN --> TM
    ING --> IDX[(Search index)]
    CMP --> IDX
    RET --> IDX
    MEM --> IDX
    Edge --> Know & Out & Tpl & In
    ACC -.-> Edge
```

*Figure 2. The nine modules and what flows between them.*

| Module | Owns | Design |
|---|---|---|
| Knowledge | Datasets, the file store, documents and their generations, chunks, metadata, tags, access lists, uploads, scanning | [02](../design/02-domain-and-data-design.md) |
| Connectors | Data sources, their links to datasets, sync runs | [05](../design/05-sources-ingestion-and-document-intelligence.md) |
| Templates | Templates of four kinds, the skill library, the function catalogue | [04](../design/04-templates-skills-and-functions.md) |
| Ingestion | Ingestion runs and stages, the stage runner, the caches, index maintenance | [05](../design/05-sources-ingestion-and-document-intelligence.md) |
| Compilation | Artifacts and their edges, the backlog and its scheduler | [06](../design/06-compiled-knowledge-and-memory.md) |
| Retrieval | The pipeline, the strategies, answers, citations, evaluation | [07](../design/07-retrieval-strategies-and-answers.md) |
| Memory | Memories, messages, extracted items, forgetting | [06](../design/06-compiled-knowledge-and-memory.md) |
| Access | The caller's tenant and principal, API keys, grants | [08](../design/08-access-tenancy-and-security.md) |
| Platform | Settings, a tenant's limits, erasure and export, outbound webhooks, status | [09](../design/09-api-hosting-and-operations.md) |

The module graph is acyclic, and an architecture test holds it: Knowledge depends on Access and Platform only; Templates on Knowledge (skills are files); Ingestion on Knowledge and Templates; Compilation on Knowledge and Templates; Retrieval on Knowledge, Templates and Compilation's navigation contract; Memory on Templates; Connectors on Knowledge and Ingestion.

## 5. Four kinds of context

| Kind | What it is | Made by | Served as |
|---|---|---|---|
| Declarative | What the documents say | Parsing, chunking, enrichment, extraction, indexing | Passages with positions; metadata; rows of table datasets |
| Compiled | What the corpus says as a whole | Compilation: trees, page indexes, wikis, timelines, the graph of entities and relations, communities and their reports | Summaries and claims as searchable records; the graph; navigation |
| Episodic | What happened in conversations | Memory: messages, and items extracted from them | Memory search, by user, agent and session |
| Procedural | How to do a task | The skill library | A skill's instructions and files, to a template's extraction or to any caller |

All four are indexed in the same search store under the same tenant scope, and found through the same pipeline.

## 6. Content in: the ingestion path

```mermaid
flowchart LR
    S[Source file] --> P[Parse] --> C[Chunk] --> E[Enrich] --> X[Extract] --> K[Compile\ndocument scope] --> M[Embed] --> I[Index\nnew generation] --> A[Activate]
    A -.-> B[Backlog:\ndataset-scope compilation]
    T[(Ingestion template\npinned by the dataset)] -.-> P & C & E & X & K & M & I
```

*Figure 3. The stages of one document. Each stage's result is stored under a key made of its inputs.*

| Property | How |
|---|---|
| Configured by a template | The dataset pins an ordered list of ingestion templates. A document takes the first whose `match` accepts it |
| Idempotent | A stage's key is the hash of what it reads and of its settings. A stage whose result exists is skipped |
| Durable | A run is a job with a lease. A lost worker's job is delivered again and the runner continues at the first stage without a result |
| Atomic for readers | A run writes a new index generation of the document and activates it in one transaction. A failed run leaves the previous generation searchable |
| Isolated where it must be | Native parsing and layout analysis run in a supervised child process |
| Bounded | Pages, images, tokens and time have budgets. What exceeds one is skipped with a warning |

A workflow engine is not part of this path. The [change document](../../design-changes/prism-rag-changes.md), section 5.8, gives the reason: the stage results already hold everything a checkpoint would.

## 7. Content out: the retrieval path

```mermaid
flowchart LR
    Q[Request\ntemplate or settings] --> ST{Strategy}
    ST -->|hybrid| PL
    ST -->|graph| GR[Entities · neighbours\ncommunity reports] --> PL
    ST -->|corrective| CR[Grade · decide\nrewrite · widen] --> PL
    ST -->|agentic| AR[Host's retriever\nover the toolset] --> PL
    ST -->|sql| SQ[Translate · validate\nexecute read-only]
    PL[One pipeline:\nscope · access · rewrite · filter · recall · rank · expand · shape]
    PL --> R[Passages with sources and a trace]
    SQ --> R
    R --> AN[Answer:\nbudget · generate · cite · check]
```

*Figure 4. Strategies over one pipeline.*

| Strategy | For | Needs |
|---|---|---|
| `hybrid` | Plain RAG | Nothing beyond the store; optional model steps |
| `graph` | Entities and their relations; questions about a whole corpus | A compiled graph, and communities for the global mode |
| `corrective` | Questions where a wrong passage costs more than a slower answer | A grader model; optionally a web search provider |
| `agentic` | Questions that need several searches and reading | A host that supplies `IAgenticRetriever`; otherwise the strategy is refused and the toolset remains |
| `sql` | Table datasets | The relational projection of the rows |

Two operations serve everything: `POST /retrieval` returns passages, and `POST /answers` returns a cited answer and stores nothing of the conversation. A third, `POST /citations:attribute`, attributes a text that the caller generated itself.

## 8. Deployment

| Host | Runs | Scales on |
|---|---|---|
| `PrismRag.Api` | The REST API, the MCP server, event streams, uploads. May host worker roles | Requests and open streams |
| `PrismRag.Worker` | Roles chosen by configuration: `ingestion`, `compilation`, `sync`, `scheduler` | The depth and age of each role's queue |
| `PrismRag.ParserHost` | Native parsing for one worker, as a supervised child process | One pool for each ingestion worker |
| `PrismRag.Migrator` | Schema and index migrations, then exits | Once for each deployment step |
| `prism-rag` | Administration and scripting from a command line | — |

| | Minimal | Standard | Scale |
|---|---|---|---|
| Application | One container: the API host with every role | API ×2, workers ×2 | Each role on its own |
| Relational store | PostgreSQL | PostgreSQL, managed or highly available | The same, with a read replica |
| Search store | PostgreSQL: `pgvector` and full text | PostgreSQL, or Qdrant, Elasticsearch | A specialised store's cluster |
| Blob store | A local volume | Object storage | The same |
| Queue | PostgreSQL | PostgreSQL | NATS, RabbitMQ or Azure Service Bus |
| Models | Prism Gateway, in process | The same | The same, or its host as one point of egress |

```mermaid
flowchart TB
    subgraph Alone["Prism-RAG alone"]
        A1[API host\nall roles] --> G1[Prism Gateway\nin process]
    end
    subgraph Suite["Inside the suite's host"]
        ST[Prism AI Studio] --> R2[Prism-RAG\nembedded]
        AG2[Prism-Agents] --> R2
        R2 --> G2[Prism Gateway\none registration]
        AG2 -.->|IAgenticRetriever\nISkillScriptRunner| R2
    end
    Alone --> PG1[(PostgreSQL · prism_rag · prism_gateway)]
    Suite --> PG2[(PostgreSQL · one schema for each component)]
```

*Figure 5. Two ways to run it. In the suite's host the same code is registered once beside the other components.*

## 9. Data ownership

| Record | Where |
|---|---|
| Datasets, documents, generations, files, templates, skills, artifacts, memories, data sources, runs | PostgreSQL, schema `prism_rag`, with row-level security on every tenant-owned table |
| Chunks, summaries, claims, entities, communities, memory items, as searchable records | The search store, in collections by embedding dimension, every record carrying its tenant |
| Source files, parsed documents, stage results, images, skill files | The blob store, content-addressed, under a tenant prefix |
| Model usage and cost | Prism Gateway's ledger. Prism-RAG keeps none |
| Users, sessions, workspaces | Not here. A tenant is an identifier and a principal is a subject |
| Conversations | Not here. `POST /answers` is given the history it needs and keeps nothing |
| Secrets of connectors | The deployment's secret store, by reference |

## 10. Trust

```mermaid
flowchart LR
    subgraph Callers["Authenticated by the host"]
        U[An end user's token]
        K[An API key]
    end
    subgraph Core["Prism-RAG"]
        AC[Access: tenant · principal · grants]
        PIPE[Pipelines]
    end
    subgraph Untrusted["Untrusted content"]
        DOC[Documents]
        WEB[Web results]
        SRCs[Source systems]
    end
    subgraph Isolated
        PH[Parser host process]
        SB[Sandbox, if the host supplies one]
    end
    Callers --> AC --> PIPE
    Untrusted --> PIPE
    PIPE --> PH
    PIPE -.-> SB
    PIPE --> GWm[Prism Gateway → model providers]
```

*Figure 6. Trust boundaries.*

| Topic | Rule |
|---|---|
| Who authenticates | The host: bearer tokens of the deployment's identity provider, and API keys that Prism-RAG stores as hashes |
| Who authorises | Prism-RAG: a principal's grants on a dataset, a memory or a template, and the access list of each document, applied inside the pipeline so that no path can skip it |
| What a model sees | Sources in delimited blocks, marked as reference material. Never a credential, and never another tenant's content |
| What a document can do | Nothing. Its text is data, its markup is not rendered, its links are fetched only through the outbound guard |
| Outbound calls | Connectors, URL import, web search and remote parsers pass an outbound guard that refuses loopback, private, link-local and metadata addresses unless allow-listed, on every redirect |
| Native code | Only in the parser host, a child process with resource limits that is restarted on a fault |

## 11. Seams

| # | From and to | What crosses | Contract | Coupling |
|---|---|---|---|---|
| S2 | Prism-Agents to Prism-RAG | Retrieval, memory, the search and navigation toolset, skills | The REST API through `PrismAI.RAG.Client`; the MCP server; or the same contracts in process | Loose by default |
| S5 | Prism AI Workflow to Prism-RAG | Cited evidence for a step | The REST API with a key | Loose |
| S10 | Prism-RAG to Prism Gateway | Chat, embedding and reranking models | `IModelGateway`, in process | Tight |
| S14 | Prism AI Studio to Prism-RAG | Templates and skills; catalogue; management; tests; citations | The REST API; or in process | Loose by default |
| Host | A host to Prism-RAG | Identity, audit, agentic retrieval, a script runner, a principal directory | Host interfaces, each with a default | In process |

Seams S3 and S4 of the suite architecture are withdrawn by the change document: Prism-RAG runs no agent of its own and no workflow.

## 12. Packages

| Package | Holds | May reference |
|---|---|---|
| `PrismAI.RAG.Abstractions` | Ports, host interfaces, the template, retrieval and memory contracts | `Microsoft.Extensions.AI.Abstractions`, `PrismAI.Gateway.Abstractions` |
| `PrismAI.RAG` | The engine: the nine modules and the infrastructure | Abstractions |
| `PrismAI.RAG.Server` | The routes and the MCP server | The engine |
| `PrismAI.RAG.Client` | The .NET client, generated from the OpenAPI description | Nothing of Prism-RAG |
| `PrismAI.RAG.Plugins.Sdk` | What a plugin author needs | Abstractions |
| `PrismAI.RAG.Plugins.*` | The shipped plugins: parsers, chunkers, enrichers, compilers, functions, strategies, search stores, blob stores, queues, secrets, connectors | The SDK |
| `PrismAI.RAG.Conformance` | The conformance kits | Abstractions |
| `PrismAI.RAG.Cli` | The tool `prism-rag` | The client |

No package references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow. An architecture test holds it.

## 13. Quality tactics

| Quality | Tactic |
|---|---|
| Answers that can be checked | Positions from parser to citation; marker validation and similarity attribution; the answer check of the corrective strategy; evaluation sets as a release gate |
| Retrieval quality | Hybrid recall with fusion, optional reranking, tag and priority features; each strategy measured against `hybrid` on a fixture corpus |
| Tenant isolation | Ambient scope; row-level security; a mandatory scope on every search and blob call; one isolation suite |
| Durability of ingestion | Leased jobs; idempotent keyed stages; atomic generation switch |
| Cost control | Per-item caches for embeddings, enrichment and extraction keyed by content; background lane for ingestion; bounded strategies |
| Swappability | Ports with capability negotiation and a conformance kit for each |
| Small to start | PostgreSQL alone carries the relational store, the search store, the queue and the leases |
| Operability | One configuration root, validated at start-up; health; the suite's telemetry names; migrations as a separate step |

## 14. Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| The carve-out leaves a gap | A capability that was reachable only through an assistant has no entry point | `POST /answers`, the published toolset and `IAgenticRetriever` are designed for exactly those. The moved suites are run against them |
| Templates cannot express what a canvas pipeline did | A workspace's custom pipeline is lost | No released installation has one. The thirteen built-in pipelines have parity tests. A graph is a flow in Prism AI Studio |
| Corrective and global graph retrieval cost more than they return | Model calls on every question | Each is measured on the evaluation fixture before it ships, and is off by default |
| Function calling in extraction grows into an agent | A second agent runtime in the suite | The port's rules: deterministic, pure, a fixed bound on rounds. The conformance kit enforces them |
| Access without an identity module | Document access lists need a directory of principals | `IPrincipalDirectory` as a host interface, with a default that maps a source principal only where it equals a subject |
| The suite documents still describe the platform | Readers find four components and seam S4 | The change document, section 8, lists each place. They are revised once the owner has decided |

## 15. Sources

- [System requirements](../product/requirements/system-requirements.md) of this product.
- [Changes to Prism-RAG](../../design-changes/prism-rag-changes.md), draft 0.3, and the [simplification plan](../../design-changes/prism-suite-simplification-plan.md), draft 0.4.
- [Suite architecture](../../architecture/prism-suite-architecture.md), draft 0.4.
- Prism-RAG as built: its [architecture overview](../../../products/Prism-RAG/docs/design/01-architecture-overview.md), [ingestion](../../../products/Prism-RAG/docs/design/05-ingestion-and-document-intelligence.md), [retrieval](../../../products/Prism-RAG/docs/design/06-retrieval-and-rag.md), [plugin architecture](../../../products/Prism-RAG/docs/design/03-plugin-architecture.md) and [implementation status](../../../products/Prism-RAG/docs/implementation/STATUS.md).
- [Prism AI Studio](../../Prism-Studio/README.md), which receives what leaves, and [Prism Gateway](../../Prism-Gateway/architecture/prism-gateway-architecture.md), which Prism-RAG depends on.
