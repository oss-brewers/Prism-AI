# 01 — Vision and Scope

## 1. Problem

Organisations hold most of their knowledge in documents that language models cannot use directly: scanned PDFs, multi-column reports, spreadsheets, slide decks, mailboxes, wikis and ticket systems. Teams that try to build assistants over this material hit the same walls:

1. **Extraction quality decides answer quality.** Naive text extraction loses tables, reading order, headings and figures, and no amount of prompt engineering recovers them.
2. **One chunking strategy does not fit all content.** A contract, a product manual, a FAQ sheet and a price list need different splitting rules.
3. **Answers must be verifiable.** Users will not act on an answer they cannot trace to a page and a passage.
4. **Hard questions need more than one retrieval.** Comparisons and multi-hop questions need planning, several searches and reading.
5. **Knowledge goes stale.** Content lives in external systems and must be synchronised, including deletions.
6. **Assistants become workflows.** Real use cases need branching, tools, code, approvals and integration with chat platforms.
7. **Platform lock-in is expensive.** Model vendors, vector stores and infrastructure choices change faster than applications do.
8. **.NET organisations lack a native option.** Platforms in this category are written for Python or Go operations teams, which leaves .NET shops integrating and operating a foreign stack.

## 2. Vision

> Give every .NET organisation a production-grade knowledge and agent platform that it can run anywhere, extend in C#, and trust — where every answer is grounded in governed content and every moving part can be replaced.

## 3. Product principles

| # | Principle | What it means in practice |
|---|---|---|
| P1 | **Quality in, quality out** | Layout-aware parsing, structure-preserving chunking and human-inspectable chunks come before clever prompting. |
| P2 | **Evidence first** | Assistants answer from retrieved content, cite it precisely, and say so when the content does not hold the answer. |
| P3 | **Everything is a plugin** | Models, stores, queues, parsers, chunkers, connectors, channels, tools and sandboxes sit behind stable contracts with conformance tests. |
| P4 | **Small to start, large to grow** | The smallest deployment is one application container and one PostgreSQL database. The same build scales out to separate worker roles and specialised stores. |
| P5 | **Explainable and observable** | Every chunk, retrieval score, model call, tool call and workflow step is inspectable and traced. |
| P6 | **Secure and tenant-safe by construction** | Tenant isolation, least privilege and secret protection are enforced in the platform, not left to each feature. |
| P7 | **API first** | Everything the web UI can do is available through the public, versioned API. The UI is one client among several. |
| P8 | **Proven by tests** | Behaviour is specified as automated tests with enforced coverage and quality gates, including retrieval-quality evaluation. |

## 4. Personas

| Persona | Role | Primary goals | Key surfaces |
|---|---|---|---|
| **Kira — Knowledge engineer** | Curates content for a business domain | Ingest documents reliably, tune parsing and chunking, fix bad chunks, verify retrieval | Datasets, ingestion pipelines, chunk viewer, retrieval testing |
| **Ben — Assistant builder** | Product or operations specialist, low-code | Build chat assistants and workflows without writing code, publish to users and chat platforms | Chat settings, agent canvas, templates, channels |
| **Dana — Application developer** | .NET or web developer | Embed retrieval and assistants into products through APIs, write custom tools and plugins | REST/OpenAI-compatible API, MCP, SDK, plugin SDK |
| **Omar — Platform operator** | DevOps / SRE | Deploy, upgrade, scale, monitor and back up the platform; control cost | Deployment profiles, admin console, CLI, telemetry |
| **Priya — Workspace administrator** | Team lead / IT owner | Manage members, model providers, sharing and usage | Workspace settings, members, model providers, usage |
| **Eli — End user** | Employee or customer | Ask questions and get trustworthy, cited answers quickly | Chat, search, embedded widgets, chat channels |
| **Sam — Security and compliance officer** | Risk owner | Verify isolation, auditability, data handling and access control | Audit log, permission model, data-retention controls |

## 5. Goals

| ID | Goal | Measured by |
|---|---|---|
| G1 | Functional equivalence with the reference implementation's core value: ingest → retrieve → answer with citations, plus agents, knowledge compilation, memory, connectors and channels | Feature parity checklist in the roadmap; acceptance tests per requirement |
| G2 | Native .NET platform on Microsoft Agent Framework and `Microsoft.Extensions.AI` | No bespoke agent or graph engine in the codebase; agent and workflow execution delegated to the framework |
| G3 | Provider independence through plugins | Every port has at least two implementations passing the same conformance suite before GA |
| G4 | Operational simplicity | Minimal profile runs with one database dependency; documented single-command local start |
| G5 | Trustworthy answers | Groundedness and citation-precision targets in NFR-QUAL met on the evaluation suite |
| G6 | Engineering quality | Coverage and mutation gates in NFR-MNT enforced in CI on every pull request |
| G7 | Safe multi-tenancy | Isolation test suite passes; no cross-tenant read or write is possible through any API |

## 6. Non-goals

- **Not a model host.** Prism-RAG calls model endpoints (cloud or local servers such as Ollama or vLLM). It does not train, fine-tune or serve large language models. Small in-process ONNX models for layout analysis and OCR are the exception.
- **Not a general data warehouse or BI tool.** Structured data is supported for retrieval and SQL question answering, not for reporting.
- **Not a document management system of record.** It stores copies for processing and retrieval; source systems stay authoritative.
- **Not a no-code application builder.** The canvas builds AI workflows, not arbitrary business applications.
- **No wire-level compatibility with the reference implementation's APIs, storage formats or front end** in the core product. A separate, optional migration toolkit covers moving data across (FR-MIG).
- **No bundled billing engine.** Usage is metered and exported; invoicing is out of scope.

## 7. Scope by release

| Release | Theme | Headline scope |
|---|---|---|
| **R1 — MVP** | Upload → ask with citations | Accounts and workspaces, model providers, datasets, upload, built-in General pipeline, hybrid retrieval, retrieval testing, chat assistants with citations, OpenAI-compatible chat API, minimal web UI, minimal deployment profile |
| **R2 — Document intelligence** | Hard documents done right | Layout-aware PDF parsing, OCR, table recognition, all built-in chunking templates, enrichment (keywords, questions, tags, summary, metadata), parent-child chunks, alternative parser plugins, chunk editor with page highlight |
| **R3 — Agents (GA)** | Build and run workflows | Agent canvas, node and tool catalogue, MCP client, code sandbox, human-in-the-loop, versions and publishing, webhooks, embedding, custom ingestion pipelines, admin console, CLI, scale deployment profile |
| **R4 — Knowledge and reach** | Deeper answers, wider reach | Agentic retrieval, knowledge compilation, memory, search apps, data-source connectors and sync, chat channels, MCP server, external retrieval API |
| **R5 — Enterprise hardening** | Operate at scale | SSO and provisioning, fine-grained permissions, quotas, additional provider plugins, migration toolkit, compliance evidence |

R1, R2 and R3 ship together as *release 1.0*, the first published release (owner decision of 2026-12-11); R4 and R5 follow. Detailed exit criteria per release are in [06 — Roadmap and release criteria](06-roadmap-and-release-criteria.md).

## 8. Success metrics

| Metric | Target at GA (release 1.0, with R3) |
|---|---|
| Time from fresh install to first cited answer | ≤ 15 minutes following the quick start |
| Answer groundedness on the evaluation suite | ≥ 0.85 mean (scale 0–1) |
| Citation precision (cited chunk supports the sentence) | ≥ 0.90 |
| Retrieval recall@10 on the evaluation suite | ≥ 0.85 |
| p95 time to first token, Naive mode, standard profile | ≤ 2.5 s |
| Ingestion throughput, text PDF, one worker (8 vCPU) | ≥ 60 pages/min excluding model latency |
| Automated test coverage (line / branch) | ≥ 85 % / ≥ 75 % overall; ≥ 95 % / ≥ 90 % for core algorithms |
| Cross-tenant isolation defects in test and audit | 0 |

## 9. Assumptions

1. Customers supply their own model endpoints or API keys; the product ships none.
2. PostgreSQL 16 or later is acceptable as the default relational store and as the default search store for small and medium deployments.
3. Containers are the primary deployment unit; Linux x64 and arm64 are the supported server platforms, with Windows supported for development.
4. Microsoft Agent Framework 1.x keeps its stable packages source-compatible within the major version.
5. Layout, OCR and table models with permissive licences are available in ONNX form and can be redistributed or downloaded at install time.

## 10. Constraints

1. Runtime: .NET 10 (LTS). C# 14.
2. Agent and workflow runtime: Microsoft Agent Framework for .NET, stable packages only in the core; preview packages only inside optional adapters.
3. Model access: `Microsoft.Extensions.AI` abstractions (`IChatClient`, `IEmbeddingGenerator`).
4. Web client: a React single-page application in TypeScript that uses only the public API.
5. Licences: all mandatory dependencies must be permissive (MIT, Apache-2.0, BSD, PostgreSQL). Copyleft or commercial dependencies are allowed only in optional plugins and must be declared in the plugin manifest.
6. Any asset, prompt or model file derived from a third-party open-source project must keep its licence notice; the product ships a third-party notices file.

## 11. Out of scope for this specification

Pricing and packaging, go-to-market, support processes, and the content of end-user documentation.
