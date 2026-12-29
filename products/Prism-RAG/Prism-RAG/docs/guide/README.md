# User guide

**Level:** Beginner → Advanced · **Status:** Describes the context layer as built in phases C0 to C6; each page says what its component tests still wait for

## In short

This guide describes every feature of Prism-RAG from the point of view of whoever uses it: a knowledge engineer writing templates, a developer calling the API or embedding Prism-RAG in a host, an agent's author, a tenant administrator. Each page starts in plain language and ends with reference detail. Prism-RAG has no screens, so every task here is an API call, a client call or a `prism-rag` command; Prism AI Studio offers screens over the same calls.

## Pages

| Page | What it covers | Level |
|---|---|---|
| [Datasets and documents](datasets-and-documents.md) | Datasets, uploads, the document lifecycle, ingestion runs and events, the file store, metadata, tag sets | Beginner → Advanced |
| [Templates and skills](templates-and-skills.md) | Writing ingestion, extraction, compilation and retrieval templates, ontologies and profiles; skills and functions; validating, testing, publishing and pinning | Intermediate → Advanced |
| [Parsing and chunking](parsing-and-chunking.md) | Formats and parsers, layout analysis, the built-in ingestion templates and their chunkers, chunk inspection and editing | Beginner → Advanced |
| [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) | Keywords, questions, summaries, tags and metadata; trees, page indexes, graphs and communities, timelines, wikis | Intermediate → Advanced |
| [Retrieval and search](retrieval-and-search.md) | The hybrid pipeline, every setting with its default, metadata filters, evaluation, the ranking formulas | Beginner → Advanced |
| [Retrieval strategies](retrieval-strategies.md) | `hybrid`, `corrective`, `graph`, `agentic` and `sql`: when to use each, their settings and bounds; the built-in retrieval templates and the profiles that set each up | Intermediate → Advanced |
| [Answers and citations](answers-and-citations.md) | Cited answers, their stream, the answer check, attributing a caller's own text | Beginner → Advanced |
| [Tools and the MCP server](tools-and-mcp.md) | The retrieval toolset as routes and as MCP tools, the MCP server, the external retrieval route | Intermediate → Advanced |
| [Memory](memory.md) | Memories, messages and items, extraction, search, forgetting an end user | Intermediate → Advanced |
| [Data sources](data-sources.md) | Connectors, links, incremental sync, prune and rebuild, permissions from the source | Intermediate → Advanced |
| [Access and API keys](access-and-api-keys.md) | Tenants, subjects, groups and permissions; tokens of an identity provider; API keys; grants; document access lists | Intermediate → Advanced |
| [Models through Prism Gateway](models-through-prism-gateway.md) | How every model is reached; connections, routes, defaults and features | Beginner → Advanced |
| [APIs, clients and the CLI](apis-sdks-and-cli.md) | REST conventions, the .NET, TypeScript and Python clients, the `prism-rag` tool, building a UI over Prism-RAG | Beginner → Advanced |
| [Embedding Prism-RAG in a host](embedding-in-a-host.md) | `AddPrismRag`, `UsePrismRag`, `MapPrismRag` with route groups and a policy, `MapPrismRagMcp`, host interfaces, in-process calls | Advanced |
| [Administration](administration.md) | Tenants, limits, retention, export and erasure; runtime settings; status, plugins and dead letters; webhooks | Intermediate → Advanced |

Sections that answer a question of their own:

| Section | What it covers |
|---|---|
| [Ontologies](templates-and-skills.md#ontologies) | The entity and relation types a knowledge graph may hold in a domain: writing one, how it narrows extraction and filters relations, its versions, the four built-in ontologies |
| [Profiles and RAG architectures](templates-and-skills.md#profiles-and-rag-architectures) | Setting a dataset up as naive, hybrid, graph, corrective, agentic, structured or wiki RAG in one call: parameters and bindings, the dry run, the built-in profiles, when one is unavailable, what applying does not do yet |
| [The built-in retrieval templates](retrieval-strategies.md#the-built-in-retrieval-templates) | What `builtin/naive`, `builtin/hybrid`, `builtin/graph`, `builtin/corrective`, `builtin/agentic`, `builtin/structured` and `builtin/wiki` set |
| [Building a UI over Prism-RAG](apis-sdks-and-cli.md#building-a-ui-over-prism-rag) | The routes a user interface such as Prism AI Studio uses to show and customise Prism-RAG, grouped by screen, and how such a host authenticates |

Start with the [quick start](../quickstart.md) for a first cited answer, then read [Datasets and documents](datasets-and-documents.md), [Templates and skills](templates-and-skills.md) and [Retrieval strategies](retrieval-strategies.md).

## Pages that left with the carve-out

The platform Prism-RAG was built from had pages for features that now belong to another component of the [Prism AI suite](../Prism-AI/README.md). They were removed:

| Former page | What it described | Now |
|---|---|---|
| Chat assistants | Assistants, conversations, publishing and embedding | Prism AI Studio, on top of [Answers and citations](answers-and-citations.md); Prism-RAG keeps no conversation |
| Agents and workflows | The canvas, nodes, runs, human-in-the-loop, custom ingestion pipelines | Prism-Agents and Prism AI Workflow; ingestion is configured by [templates](templates-and-skills.md) |
| Tools, MCP and sandbox | Agent tools, the MCP client, the code sandbox | Prism-Agents; what stays is Prism-RAG's own [toolset and MCP server](tools-and-mcp.md) |
| Workspaces and accounts | Users, sign-in, passwords, members, invitations, embed tokens | The identity provider and Prism AI Studio; see [Access and API keys](access-and-api-keys.md) |
| Model providers | Provider instances, model management, default models | Prism Gateway; see [Models through Prism Gateway](models-through-prism-gateway.md) |
| Data sources and channels | Connectors, and chat channels on messaging platforms | [Data sources](data-sources.md) stay; channels left with the assistants |
| Skill spaces | Skills in the file manager for agents | The [skill library](templates-and-skills.md#writing-a-skill) |

## Conventions on these pages

- **Status** at the top of each page says what is built and what its tests still wait for. The packages of the build plan are C0.1 to C7.6, recorded in the design set's [status](../../../design/implementation/STATUS.md).
- Routes are written with their full path under `/rag/v1`, or abbreviated with `…/` after their first mention.
- Settings are written as configuration keys (`Prism:Rag:Memory:DuplicateSimilarity`); as environment variables they are `Prism__Rag__Memory__DuplicateSimilarity`.
- New words are explained on first use; the [glossary](../reference/glossary.md) has them all.

## Related

- [Getting started](../getting-started/what-is-prism-rag.md) · [Core concepts](../getting-started/core-concepts.md) · [Glossary](../reference/glossary.md) · [FAQ](../reference/faq.md) · [What works today](../current-status.md)
- [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Operating](../operate/README.md) · [API and MCP reference](../reference/api.md)
