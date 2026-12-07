# User guide

**Level:** Beginner → Advanced · **Status:** Partly available — accounts, workspaces, API keys, the API conventions, the client libraries, the CLI and administration basics are available now; everything else is designed and arrives with the release named on each page

## In short

This guide describes every feature of Prism-RAG from the point of view of the people who use it: what the feature is for, how you use it, and the exact settings and limits it has. Each page starts in plain language and ends with reference detail for experts. Most features are designed but not yet built; every page says at the top what you can use today, and marks designed behaviour with "will" or "is designed to", with the work package and release that deliver it.

## How the pages fit together

```mermaid
flowchart LR
    A[Workspaces and accounts] --> M[Model providers]
    M --> D[Datasets and documents]
    D --> P[Parsing and chunking]
    P --> E[Enrichment and<br/>knowledge compilation]
    E --> R[Retrieval and search]
    R --> C[Chat assistants]
    R --> G[Agents and workflows]
    G --> T[Tools, MCP and sandbox]
    G --> Me[Memory]
    D --> S[Data sources and channels]
    C --> S
    A --> X[APIs, SDKs and the CLI]
    A --> Ad[Administration]
```

Read them in this order the first time: set up a workspace and a model, load documents, tune how they are read and found, then build assistants and agents on top. Developers and administrators can jump straight to the last two pages.

## Pages

| Page | What it covers | Level | Status |
|---|---|---|---|
| [Workspaces and accounts](workspaces-and-accounts.md) | Users, bootstrap, sign-in, passwords, roles, workspaces, members, invitations, API keys and their scopes, embed tokens | Beginner → Advanced | **Available now** (embed-token routes R3; external sign-in R3; MFA R5) |
| [Model providers](model-providers.md) | Connecting LLM, embedding, rerank, vision and speech providers; default models; usage; limits and resilience | Beginner → Advanced | Designed — Phase 2 (R1); rerank R2; more providers R3 |
| [Datasets and documents](datasets-and-documents.md) | Datasets, upload, the document lifecycle, ingestion runs and logs, re-parsing, the file manager, metadata, tag sets | Beginner → Advanced | Designed — Phase 3 (R1); file manager and metadata R2 |
| [Parsing and chunking](parsing-and-chunking.md) | Formats and parsing modes, layout analysis, the twelve chunking templates and when to use each, chunk viewing and editing | Beginner → Advanced | Designed — R1 (text formats, General, One); R2 (the rest) |
| [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) | Keywords, questions, summaries, tags and metadata; what gets embedded; trees, graphs, timelines, mind maps, wikis and skills | Intermediate → Advanced | Designed — R2 (enrichment); R4 (compilation, tags) |
| [Retrieval and search](retrieval-and-search.md) | Hybrid search explained; every setting with its default; metadata filters; retrieval testing; citations; agentic retrieval; search apps; the ranking formulas | Beginner → Advanced | Designed — R1 (core); R2 (rerank, filters); R4 (agentic, search apps) |
| [Chat assistants](chat-assistants.md) | Creating an assistant, prompts and variables, conversations, streaming, citations, publishing and embedding | Beginner → Advanced | Designed — R1 (core); R3 (publishing); R4 (agentic, voice) |
| [Agents and workflows](agents-and-workflows.md) | The canvas, the node catalogue, templates, test runs and traces, durable runs, human-in-the-loop, webhooks, custom ingestion pipelines | Beginner → Advanced | Designed — R3; some nodes R4 |
| [Tools, MCP and sandbox](tools-mcp-and-sandbox.md) | Built-in tools, tool credentials, approvals, the MCP client, the code sandbox and its providers | Intermediate → Advanced | Designed — R3 |
| [Skill spaces](skill-spaces.md) | Skills in the file manager: their format, indexing, search, and giving an Agent node skills it loads on demand | Beginner → Intermediate | **Available** (WP-10.6, R5) |
| [Memory](memory.md) | Memories, memory types, extraction, forgetting, isolation, use from agents | Intermediate → Advanced | Designed — R4 |
| [Data sources and channels](data-sources-and-channels.md) | Connectors, links, incremental sync, prune and rebuild; chat channels on Teams, Slack, Discord, Telegram, WhatsApp | Intermediate → Advanced | Framework through the API (WP-8.1, WP-8.2); the rest R4 |
| [APIs, SDKs and the CLI](apis-sdks-and-cli.md) | REST conventions (errors, paging, idempotency, entity tags, streaming, operations, limits), the .NET and TypeScript clients, the `prismrag` CLI, the OpenAI-compatible API, widgets, the MCP server, webhooks | Beginner → Advanced | **Partly available** — conventions, clients and CLI core now; the rest R1–R4 |
| [Administration](administration.md) | Runtime settings, the audit log with export and verification, system information, health, usage, quotas, retention and workspace export; the designed admin console | Intermediate → Advanced | **Partly available** — settings, audit, system info, usage, quotas, retention and export now; console R3 |

## What you can do today

With the current build ([Run it locally](../getting-started/run-locally.md)):

1. Bootstrap the first administrator and sign in, in the browser or with `prismrag admin bootstrap` and `prismrag auth login`.
2. Create workspaces, invite members, change roles, switch workspaces.
3. Create, list and revoke API keys, and call the API with one.
4. As a platform administrator, change runtime settings and read, export and verify the audit log.
5. Use the .NET and TypeScript client libraries against the API.

Everything else on these pages is the design the platform is being built to. See [What works today](../current-status.md) for the progress of each phase.

## Conventions on these pages

- **Status** at the top of each page: *Available now*, *Partly available* (the page says which part), or *Designed — arrives with WP-x.y (release Rn)*. Subsections are marked when a page mixes them. Phase 1 work is complete but awaiting review; it is described as available.
- **Requirement ids** such as FR-RET-002 point to the [functional requirements](../../../product/02-functional-requirements.md); **WP-x.y** to the [implementation plan](../../../implementation/README.md).
- **"Designed shape"** labels code samples for features that do not exist yet.
- Names of settings, routes, commands and types are the normative names of the specifications and the code. Where the specifications and the code disagree, the page says so.
- New words are explained on first use; the [glossary](../reference/glossary.md) has them all.

## Related

- [Getting started](../getting-started/what-is-prism-rag.md) · [Core concepts](../getting-started/core-concepts.md) · [Glossary](../reference/glossary.md) · [FAQ](../reference/faq.md) · [What works today](../current-status.md)
- [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Operating](../operate/README.md)
- Specifications: [product](../../../product/README.md), [design](../../../design/README.md), [implementation](../../../implementation/README.md), [traceability matrix](../../../implementation/12-traceability-matrix.md)
