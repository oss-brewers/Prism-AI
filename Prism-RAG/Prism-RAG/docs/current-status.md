# What works today

**Level:** Beginner · **Status:** Snapshot of 2026-11-30. The live source of truth is [`implementation/STATUS.md`](../../implementation/STATUS.md)

## In short

Prism-RAG is being built one *work package* at a time, in the order set by the [implementation plan](../../implementation/README.md). The work of releases R1 (upload, then ask with citations) and R2 (document intelligence) is built: accounts and workspaces, model providers, datasets and ingestion, layout-aware parsing, every chunking template, enrichment, hybrid retrieval, chat assistants, the chunk editor, two search stores and two Docker Compose profiles. Agents and workflows (R3) and everything after them are fully designed but not yet built. This page explains how the work is organised, shows what you can use now, and shows how to check progress yourself.

## How the work is organised

The plan cuts the product into **131 work packages** grouped in **eleven phases**. Phases ship as **releases**:

| Release | Theme | Built by phases | What it gives you |
|---|---|---|---|
| **R1 — MVP** | Upload → ask with citations | 0 Foundations, 1 Platform core, 2 Model gateway, 3 Knowledge and ingestion, 4 Retrieval and chat | Accounts and workspaces, model providers, datasets, upload, the General and One templates, hybrid retrieval, retrieval testing, chat assistants with citations, an OpenAI-compatible chat API, a minimal web client, the Minimal Docker Compose profile |
| **R2 — Document intelligence** | Hard documents done right | 5 | Layout-aware PDF parsing, OCR, tables, every chunking template, enrichment, parent-child chunks, the chunk editor, a second search store |
| **R3 — Agents (general availability)** | Build and run workflows | 6 Agents and workflows, 9 General availability | The agent canvas, nodes, tools, MCP client, code sandbox, human-in-the-loop, publishing and embedding, custom ingestion pipelines, the admin console, the full CLI, the scale profile |
| **R4 — Knowledge and reach** | Deeper answers, wider reach | 7 Knowledge depth, 8 Reach | Agentic retrieval, knowledge compilation, memory, search apps, data-source connectors and sync, chat channels, the MCP server |
| **R5 — Enterprise hardening** | Operate at scale | 10 | Multi-factor authentication and provisioning, fine-grained permissions, quotas, more provider plugins, the migration toolkit |

A work package is named `WP-<phase>.<number>`; for example WP-4.9 is the ninth package of Phase 4 (the OpenAI-compatible API). Each one lists the tests to write first, the code to write, the coverage it must reach and the checks that prove it done. See [Specifications and work packages](contributing/specifications-and-work-packages.md) for how that works.

## Where things stand

| Phase | Release | Work packages | Done | In review | Not started |
|---|---|---|---|---|---|
| 0 — Foundations | R1 | 10 | 7 | 3 | 0 |
| 1 — Platform core | R1 | 12 | 1 | 11 | 0 |
| 2 — Model gateway | R1 | 9 | 1 | 8 | 0 |
| 3 — Knowledge and ingestion | R1 | 15 | 3 | 12 | 0 |
| 4 — Retrieval and chat | R1 | 12 | 3 | 9 | 0 |
| 5 — Document intelligence | R2 | 14 | 0 | 14 | 0 |
| 6 — Agents and workflows | R3 | 18 | 0 | 0 | 18 |
| 7 — Knowledge depth | R4 | 11 | 0 | 0 | 11 |
| 8 — Reach | R4 | 11 | 0 | 0 | 11 |
| 9 — General availability | R3 | 12 | 0 | 0 | 12 |
| 10 — Enterprise hardening | R5 | 7 | 0 | 0 | 7 |

*In review* means the code is complete and its checks pass, but the package waits for a person: a report to read, a dashboard to look at, or a package it depends on that is itself in review. The code of every package in review is in the repository and can be used.

## What you can use now

| Area | What works | Where to read |
|---|---|---|
| **Run the platform** | The Minimal Docker Compose profile (one container) and the Standard profile (API and worker apart, with optional layout models and Qdrant); for development, one command starts everything with the Aspire dashboard | [Quick start](quickstart.md), [Deployment profiles](operate/deployment-profiles.md), [Run it locally](getting-started/run-locally.md) |
| **Accounts, workspaces, keys** | Registration, sign-in, the first administrator's bootstrap; workspaces, members, roles and invitations; scoped API keys | [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **Administration** | System information, runtime settings, a tamper-evident audit log, operation status, search store maintenance (migrate, verify, rebuild) | [Administration](guide/administration.md) |
| **Model providers** | OpenAI, OpenAI-compatible and Ollama providers, default models per capability, metering, retries and rate limits, rerank models over HTTP | [Model providers](guide/model-providers.md) |
| **Datasets and documents** | Datasets with parsing settings, resumable uploads, a file manager, URL import, metadata, ingestion with live progress, re-embedding with a new model | [Datasets and documents](guide/datasets-and-documents.md) |
| **Parsing and chunking** | PDF (plain text and layout-aware, with OCR and table structure, on an installable model pack), Office, HTML, EPUB, e-mail, images, audio, alternative and remote parsers in an isolated parser host; all twelve templates, parent-child chunks; the chunk viewer and editor | [Parsing and chunking](guide/parsing-and-chunking.md) |
| **Enrichment** | Keywords, questions, summaries and metadata generated per chunk by a language model | [Enrichment and knowledge compilation](guide/enrichment-and-knowledge-compilation.md) |
| **Retrieval** | Hybrid search with fusion, rerank, query expansion, cross-language retrieval, metadata filters, the retrieval test page; Chinese, Japanese and Korean keyword matching; PostgreSQL or Qdrant as the search store | [Retrieval and search](guide/retrieval-and-search.md) |
| **Chat** | Assistants over datasets, conversations with cited answers, streaming, an OpenAI-compatible chat API | [Chat assistants](guide/chat-assistants.md) |
| **APIs, clients and the CLI** | The versioned REST API with its committed description, the .NET and TypeScript clients, and `prismrag` | [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) |
| **Plugin system** | Every port contract, compiled-in and allow-listed dynamic plugins, the plugin SDK, conformance kits packed as NuGet packages | [Extending Prism-RAG](extending/README.md) |
| **Build and quality gates** | Formatting, analysers, coverage, mutation, architecture, API, licence, evaluation and release checks, run by `./build.ps1` and by the pipeline on every push | [Building and testing](contributing/building-and-testing.md), [Quality gates](contributing/quality-gates.md) |

## What is not built yet

Everything below is specified in full and planned, but you cannot use it yet:

| Capability | Release | First work packages |
|---|---|---|
| The agent canvas, nodes, tools, MCP client, sandbox, publishing, custom ingestion pipelines | R3 | WP-6.1 to WP-6.18 |
| External sign-in, the admin console, quotas, the full CLI, Kubernetes assets, object storage and broker plugins | R3 | WP-9.1 to WP-9.12 |
| Agentic retrieval, knowledge compilation, memory, search apps | R4 | WP-7.1 to WP-7.11 |
| Connectors, chat channels, MCP server, external retrieval API, the Standard profile's remaining services | R4 | WP-8.1 to WP-8.11 |
| Migration toolkit (two-step verification and SCIM provisioning are built, in review: WP-10.1; explicit grants on resources and document access lists from source permissions are built, in review: WP-10.2) | R5 | WP-10.1 to WP-10.7 |

## Check progress yourself

- Open [`implementation/STATUS.md`](../../implementation/STATUS.md). Its summary table is regenerated by `./build.ps1 status`, and every started work package has a record listing what was built, the tests that prove it, and any deviation from the plan.
- Run `./build.ps1` with no arguments from the `Prism-RAG/` folder. Build targets that do not exist yet are marked with `-` and name the work package that will add them.
- Call `GET /api/v1/system/info` on a running API host, or run `prismrag admin status`, to see the version, host roles and loaded plugins of a deployment.

## Related

- [Roadmap and release criteria](../../product/06-roadmap-and-release-criteria.md): the capability checklist per release and each release's exit criteria
- [Implementation plan](../../implementation/README.md): phases, milestones and effort
- [FAQ](reference/faq.md)
