# What works today

**Level:** Beginner · **Status:** Snapshot of 2026-11-27. The live source of truth is [`implementation/STATUS.md`](../../implementation/STATUS.md)

## In short

Prism-RAG is being built one *work package* at a time, in the order set by the [implementation plan](../../implementation/README.md). So far the foundations and the platform core are built: accounts, workspaces, API keys, administration, the plugin system, the hosts, the command-line tool and the web shell. Everything that deals with models, documents, search, chat and agents is fully designed but not yet built. This page explains how the work is organised, shows what you can use now, and shows how to check progress yourself.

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
| 3 — Knowledge and ingestion | R1 | 15 | 3 | 8 | 4 |
| 4 — Retrieval and chat | R1 | 12 | 0 | 0 | 12 |
| 5 — Document intelligence | R2 | 14 | 0 | 0 | 14 |
| 6 — Agents and workflows | R3 | 18 | 0 | 0 | 18 |
| 7 — Knowledge depth | R4 | 11 | 0 | 0 | 11 |
| 8 — Reach | R4 | 11 | 0 | 0 | 11 |
| 9 — General availability | R3 | 12 | 0 | 0 | 12 |
| 10 — Enterprise hardening | R5 | 7 | 0 | 0 | 7 |

*In review* means the code is complete and its checks pass, but the package waits for a person: a report to read, a dashboard to look at, or a package it depends on that is itself in review. The code of every package in review is in the repository and can be used.

## What you can use now

| Area | What works | Where to read |
|---|---|---|
| **Run the platform locally** | One command starts PostgreSQL (with `pgvector`), the migrator, the API host, the worker and the web client's development server, with the Aspire dashboard for logs, traces and metrics | [Run it locally](getting-started/run-locally.md) |
| **First administrator** | A new deployment prints a one-time bootstrap code; you create the first platform administrator with it from the web client, the CLI or the API | [Run it locally](getting-started/run-locally.md), [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **Accounts** | Registration, sign-in and sign-out, profile, password change and reset, e-mail confirmation | [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **Workspaces** | Create, rename, delete, transfer and leave workspaces; members and roles; invitations | [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **API keys and embed tokens** | Workspace-scoped API keys with scopes and expiry, managed from a signed-in session. Embed tokens (for public use of one published item) are issued, checked and revoked inside the platform, but nothing publishes items yet: publishing arrives in R3 | [Workspaces and accounts](guide/workspaces-and-accounts.md) |
| **Administration** | System information, runtime settings, a tamper-evident audit log with export and verification, long-running operation status | [Administration](guide/administration.md) |
| **Model providers (API)** | The catalogue of installed provider plugins, provider instances with encrypted keys and connection checks, the models of each instance (discovered, preset or added by hand, enabled or disabled), and default models per capability, with operator defaults for new workspaces. The OpenAI, OpenAI-compatible and Ollama provider plugins connect real models (WP-2.5, WP-2.6) | [Model providers](guide/model-providers.md) |
| **REST API** | Versioned API under `/api/v1`, described by the committed [`openapi/v1.json`](../openapi/v1.json) and checked for breaking changes | [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) |
| **Client libraries** | A .NET client (`PrismRag.Client`) and a TypeScript client (`@prismrag/client`), both generated from the API description | [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) |
| **Command-line tool** | `prismrag auth`, `workspace`, `key` and `admin` commands | [APIs, SDKs and the CLI](guide/apis-sdks-and-cli.md) |
| **Web client** | Sign-in, registration, bootstrap, password reset, invitations, profile, members, API keys, administration | [Run it locally](getting-started/run-locally.md) |
| **Plugin system** | Every port contract (contract version 1.0), the loader with compiled-in and allow-listed dynamic plugins, the plugin SDK and the `prismrag-plugin` project template | [Extending Prism-RAG](extending/README.md) |
| **Built-in plugins** | PostgreSQL job queue, event bus and leases; filesystem blob store; Data Protection secret store; an in-memory plugin for development and tests | [Port reference](extending/port-reference.md) |
| **Conformance kits** | Reusable test suites that every implementation of a port must pass, and the test toolkit, both packed as NuGet packages | [Conformance kits](extending/conformance-kits.md) |
| **Build and quality gates** | Formatting, analysers, coverage, mutation, architecture, API and licence checks, run by `./build.ps1` and by the pipeline on every push | [Building and testing](contributing/building-and-testing.md), [Quality gates](contributing/quality-gates.md) |

## What is not built yet

Everything below is specified in full and planned, but you cannot use it yet:

| Capability | Release | First work packages |
|---|---|---|
| Provider plugins (OpenAI, OpenAI-compatible, Ollama), the model resolver and gateway, usage metering, the settings pages and CLI for models | R1 | WP-2.2 to WP-2.9 |
| Datasets, document upload, parsing, chunking, embedding and indexing | R1 | WP-3.1 to WP-3.13 |
| Hybrid retrieval, retrieval testing, citations | R1 | WP-4.1 to WP-4.5 |
| Chat assistants, conversations, the OpenAI-compatible API, the chat UI | R1 | WP-4.6 to WP-4.10 |
| Docker Compose Minimal profile and the quick-start guide (`docs/quickstart.md`) | R1 | WP-4.12 |
| Layout-aware PDF, OCR, all chunking templates, enrichment, reranking, the chunk editor | R2 | WP-5.1 to WP-5.14 |
| The agent canvas, nodes, tools, MCP client, sandbox, publishing | R3 | WP-6.1 to WP-6.18 |
| External sign-in, the admin console, quotas, full CLI, deployment assets | R3 | WP-9.1 to WP-9.12 |
| Agentic retrieval, knowledge compilation, memory, search apps | R4 | WP-7.1 to WP-7.11 |
| Connectors, chat channels, MCP server, external retrieval API | R4 | WP-8.1 to WP-8.11 |
| Multi-factor authentication, fine-grained permissions, migration toolkit | R5 | WP-10.1 to WP-10.7 |

**Phase 2 — Model gateway** is complete: provider instances and default models (WP-2.1), the model resolver (WP-2.2) the gateway that meters, traces and rate-limits every model call (WP-2.3), the token counters and budgets that fit a prompt to a model (WP-2.4), the OpenAI and OpenAI-compatible provider plugins with the model conformance kits (WP-2.5), the Ollama plugin for a local model server (WP-2.6), usage metering with its report (WP-2.7), retries, circuit breakers, the guard against private addresses and the error mapping of provider calls (WP-2.8), and the model settings pages, the playground and the CLI's `provider` and `model` commands (WP-2.9) are complete. **Phase 3 — Knowledge and ingestion** has begun: datasets, with their parsing settings, sharing and background purge, are available through the API (WP-3.1), and so are documents: streamed and resumable uploads stored once per workspace by content, listing, renaming, enabling, deleting and downloading them (WP-3.2). The PostgreSQL search store is available: hybrid search with lexical and vector legs fused in one statement, filters, facets, highlights and ordered scans, isolated by workspace (WP-3.3). The standard text analyser tokenises, folds and stems English, German, French and Spanish, and tells the language of a text (WP-3.4). Canvas documents for pipelines and agents are read, validated and compiled into Agent Framework workflows, and the two built-in pipelines compile (WP-3.5); the stages that run in them come with the next packages. Plain text, Markdown, JSON, XML, CSV, HTML, Word and Excel files are parsed into the document model, with conformance kits for parsers and chunkers (WP-3.7), and so are digital PDF files, read as plain text with the page and position of every block, page ranges and headings from the outline (WP-3.8). Parsed documents are cut into chunks by the token chunker of the General template, with delimiters, overlap and context windows around tables and figures, or kept whole by the One template (WP-3.9). Runs are executed behind a workflow host port, with an in-memory host and the conformance kit every host must pass (WP-3.15). The workflow run service starts, observes, resumes and cancels runs, keeps their checkpoints in PostgreSQL, and runs them on the built-in host, which stores every event before it is delivered and carries a run on after the process that held it dies (WP-3.6). Documents are queued for ingestion one run each, by hand or on upload; a worker runs each through its pipeline, with live progress over a server-sent event stream, cancel within seconds, retries of failures that may pass, and an ingestion log per dataset and a task list per workspace (WP-3.10). The stages that do the work come with the next packages. WP-3.14, a fit probe of Prism Flowline as a host, waits on an update of Prism Flowline itself.

## Check progress yourself

- Open [`implementation/STATUS.md`](../../implementation/STATUS.md). Its summary table is regenerated by `./build.ps1 status`, and every started work package has a record listing what was built, the tests that prove it, and any deviation from the plan.
- Run `./build.ps1` with no arguments from the `Prism-RAG/` folder. Build targets that do not exist yet are marked with `-` and name the work package that will add them.
- Call `GET /api/v1/system/info` on a running API host, or run `prismrag admin status`, to see the version, host roles and loaded plugins of a deployment.

## Related

- [Roadmap and release criteria](../../product/06-roadmap-and-release-criteria.md): the capability checklist per release and each release's exit criteria
- [Implementation plan](../../implementation/README.md): phases, milestones and effort
- [FAQ](reference/faq.md)
