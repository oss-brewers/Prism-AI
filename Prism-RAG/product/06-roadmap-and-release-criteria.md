# 06 — Roadmap and Release Criteria

## 1. Release train

Releases are cumulative. Each release is shippable on its own and is gated by the exit criteria below. Engineering phases that build each release are defined in the `implementation/` folder.

**Release 1.0.** On 2026-12-11 the repository owner decided that R1, R2 and R3 ship together as one release, *release 1.0*, the first that is published. R1, R2 and R3 remain the scope tiers that requirement priorities map to, and their exit criteria are unchanged: release 1.0 ships when every criterion of sections 4.1 to 4.4 (E0, E1, E2 and E3) holds on one release commit. No build is published at the end of R1 or R2. R4 and R5 remain later releases, each gated as before.

| Release | Theme | Requirement scope | Engineering phases |
|---|---|---|---|
| **R1 — MVP** | Upload → ask with citations | All **P0** requirements | 0–4 |
| **R2 — Document intelligence** | Hard documents done right | P1 in FR-PARSE, FR-CHUNK, FR-ENR, FR-IDX, FR-CHK, FR-FILE, FR-DS | 5 |
| **R3 — Agents (GA)** | Build and run workflows | P1 in FR-AGT, FR-TOOL, FR-ING-030…033, FR-ID, FR-MOD, FR-API, FR-ADM, FR-EXT (except FR-EXT-010, moved to R4); all NFR targets | 6, 9 (GA part) |
| **R4 — Knowledge and reach** | Deeper answers, wider reach | All **P2** requirements, and FR-EXT-010 | 7–8 |
| **R5 — Enterprise hardening** | Operate at scale | Selected **P3**, additional provider plugins, migration toolkit | 10 |

## 2. Capability checklist

Status of each capability family by release (● delivered, ◐ partial, ○ not yet).

| Capability | R1 | R2 | R3 | R4 | R5 |
|---|---|---|---|---|---|
| Accounts, workspaces, API keys | ● | ● | ● | ● | ● |
| Roles, invitations, sharing scopes | ◐ | ◐ | ● | ● | ● |
| External sign-in (OIDC) | ○ | ○ | ● | ● | ● |
| Model providers: chat, embedding | ● | ● | ● | ● | ● |
| Model providers: rerank, vision, speech, OCR | ○ | ● | ● | ● | ● |
| Datasets and documents | ● | ● | ● | ● | ● |
| Plain-text and Office parsing | ● | ● | ● | ● | ● |
| Layout-aware PDF, OCR, tables | ○ | ● | ● | ● | ● |
| Alternative parser plugins | ○ | ◐ | ● | ● | ● |
| General and One templates | ● | ● | ● | ● | ● |
| All other chunking templates | ○ | ● | ● | ● | ● |
| Enrichment (keywords, questions, summary, metadata, tags) | ○ | ● | ● | ● | ● |
| Chunk viewer and editor | ◐ | ● | ● | ● | ● |
| File manager | ○ | ● | ● | ● | ● |
| Hybrid retrieval and retrieval testing | ● | ● | ● | ● | ● |
| Reranking, metadata filters, cross-language | ○ | ● | ● | ● | ● |
| Chat assistants with citations | ● | ● | ● | ● | ● |
| OpenAI-compatible API | ● | ● | ● | ● | ● |
| Publish and embed | ○ | ○ | ● | ● | ● |
| Agent canvas, nodes, runs | ○ | ○ | ● | ● | ● |
| Choice of workflow host (built-in, Prism Workflow) | ○ | ○ | ◐ | ● | ● |
| Tools, MCP client, code sandbox | ○ | ○ | ● | ● | ● |
| Custom ingestion pipelines | ○ | ○ | ● | ● | ● |
| Admin console, CLI, usage | ◐ | ◐ | ● | ● | ● |
| Agentic retrieval | ○ | ○ | ○ | ● | ● |
| Knowledge compilation | ○ | ○ | ○ | ● | ● |
| Memory | ○ | ○ | ○ | ● | ● |
| Search apps | ○ | ○ | ○ | ● | ● |
| Data sources and sync | ○ | ○ | ○ | ● | ● |
| Chat channels | ○ | ○ | ○ | ● | ● |
| MCP server, external retrieval API | ○ | ○ | ○ | ● | ● |
| Minimal deployment profile | ● | ● | ● | ● | ● |
| Standard and scale profiles | ○ | ◐ | ● | ● | ● |
| Second search-store plugin | ○ | ● | ● | ● | ● |
| SSO provisioning, fine-grained permissions, quotas | ○ | ○ | ○ | ◐ | ● |
| Migration toolkit | ○ | ○ | ○ | ○ | ● |

The Prism Workflow host (FR-EXT-010) moved from R3 to R4 on 2026-12-11, under the rule of its work package (WP-6.18): the changes to Prism Workflow that it needs (decision D12 of `todo.md`) are not made, and release 1.0 does not wait for them. R3 ships the workflow-host port with the built-in host.

## 3. MVP definition (R1)

**In:** email/password accounts with bootstrap; personal workspaces; API keys; model providers (OpenAI, OpenAI-compatible, Ollama) with chat and embedding; datasets; document upload; ingestion with the General and One templates over PDF (text), DOCX, XLSX, CSV, TXT, Markdown and HTML; atomic re-parse, cancel, retry, live progress, ingestion log; PostgreSQL as relational, search, queue and blob store (filesystem blobs); hybrid retrieval with threshold, weight and top-N; retrieval testing; chat assistants (Naive mode) with streaming and structured citations; conversations; OpenAI-compatible chat completions; REST API with OpenAPI; minimal web UI for the J1 journey; minimal deployment profile; telemetry; all engineering quality gates.

**Out (deferred):** everything marked P1–P3.

## 4. Exit criteria

A release ships only when every criterion for it, and for all earlier releases, holds. Release 1.0 is gated by sections 4.1 to 4.4 together.

E0-7 has no previous release to upgrade from for release 1.0. It is met there by the upgrade tests of the schema and of the checkpoints of suspended runs (`UpgradeTests`, `SchemaGuardTests`, `CheckpointEnvelopeCompatibilityTests`); the upgrade from release 1.0 on a populated deployment is tested from the next release on.

### 4.1 All releases

| # | Criterion |
|---|---|
| E0-1 | Every in-scope requirement has at least one passing automated acceptance test linked in the traceability matrix. |
| E0-2 | Coverage gates NFR-MNT-001…003 pass on the release commit. |
| E0-3 | Conformance suites pass for every shipped plugin (NFR-MNT-005). |
| E0-4 | Architecture tests pass with zero violations (NFR-MNT-006). |
| E0-5 | No open defect of severity *critical* or *high*; all *medium* defects triaged with owner and target. |
| E0-6 | Dependency and image vulnerability scans show no unmitigated high or critical finding; SBOM published. |
| E0-7 | Upgrade from the previous release tested on a populated deployment, including suspended runs from R3 onward. |
| E0-8 | Documentation for every in-scope feature and configuration option is published. |
| E0-9 | Isolation test suite reports zero cross-workspace access (NFR-SEC-001). |

### 4.2 R1 — MVP

| # | Criterion |
|---|---|
| E1-1 | Journey J1 passes as an automated end-to-end test on the minimal profile. |
| E1-2 | A first-time tester completes J1 in ≤ 15 minutes from the quick start. |
| E1-3 | NFR-PERF-001, 002 and 010 met on a 100,000-chunk corpus. |
| E1-4 | NFR-QUAL-001, 003 and 004 met on the MVP evaluation subset. |
| E1-5 | Re-parse atomicity (FR-ING-005) demonstrated under continuous query load. |

### 4.3 R2 — Document intelligence

| # | Criterion |
|---|---|
| E2-1 | Journey J2 passes end to end. |
| E2-2 | NFR-QUAL-007 met on the parser golden set; NFR-PERF-011 met. |
| E2-3 | Every chunking template has golden-file tests on at least three fixture documents. |
| E2-4 | Parser crash isolation (FR-PARSE-040) demonstrated by fault injection. |
| E2-5 | A second search-store plugin passes the full conformance and end-to-end suites. |

### 4.4 R3 — Agents (GA)

| # | Criterion |
|---|---|
| E3-1 | Journeys J3, J4, J7 and J8 pass end to end. |
| E3-2 | All NFR targets met on the reference corpus and hardware. |
| E3-3 | Durable run recovery (FR-AGT-043) demonstrated by killing hosts mid-run in the chaos suite. |
| E3-4 | Sandbox escape, SSRF, XSS and prompt-injection test sets pass (NFR-SEC-008…011). |
| E3-5 | Independent penetration test complete with no open high or critical finding (NFR-SEC-017). |
| E3-6 | Accessibility audit passes WCAG 2.2 AA on the top 20 screens (NFR-UX-001). |
| E3-7 | Scale profile deployed from generated assets and soak-tested for 72 hours. |
| E3-8 | Mutation score gate NFR-MNT-004 met. |
| E3-9 | Every shipped agent template runs green in the template regression suite. |

### 4.5 R4 — Knowledge and reach

| # | Criterion |
|---|---|
| E4-1 | Journeys J5 and J6 pass end to end. |
| E4-2 | NFR-QUAL-009 met (agentic gain on multi-hop subset). |
| E4-3 | Each compilation template passes structural validity and groundedness checks on the fixture corpus. |
| E4-4 | Tier-1 connectors and first-party channels pass their conformance suites; incremental sync and prune verified against fake sources. |
| E4-5 | Dataset-level compilation shown not to delay document availability (FR-KC-020). |

### 4.6 R5 — Enterprise hardening

| # | Criterion |
|---|---|
| E5-1 | NFR-SCALE-003 and 005 demonstrated. |
| E5-2 | Migration toolkit imports the fixture deployment and passes its acceptance tests. |
| E5-3 | Compliance evidence pack assembled (controls mapping, audit samples, data-flow inventory). |

## 5. Risks

| ID | Risk | Likelihood | Impact | Mitigation | Owner phase |
|---|---|---|---|---|---|
| R-01 | Layout, OCR and table models with acceptable licences underperform targets on CPU | Medium | High | Phase 0 spike with measured accuracy and throughput; keep remote parser plugins as a first-class alternative; define the model pack as replaceable | 0, 5 |
| R-02 | Agent Framework preview packages (hosting, protocol adapters, sandbox helpers) change incompatibly | High | Medium | Core depends on stable packages only; previews confined to optional adapter projects behind our own ports; version pinned centrally with an upgrade test job | 0, 6 |
| R-03 | Canvas editor performance, nested containers or keyboard operation fall short of NFR-PERF-020 and the accessibility targets | Low | High | The canvas is built on an established React graph library; a short Phase 0 validation measures performance and settles the container, keyboard and state patterns before the editor is built | 0, 6 |
| R-04 | PostgreSQL as search store cannot meet latency at the larger corpus sizes | Medium | Medium | Targets for it are capped at 5 million chunks; specialised store plugins delivered in R2; conformance suite guarantees swap | 3, 5 |
| R-05 | Citation quality depends on model behaviour and varies by provider | Medium | High | Two-stage citation (markers plus similarity fallback); evaluation gate per supported model family; documented model recommendations | 4 |
| R-06 | Cost and latency of enrichment and compilation at scale | High | Medium | Batching, caching by content hash, cost surfaced before enabling, per-workspace quotas | 5, 7 |
| R-07 | Scope breadth (connectors, channels, tools) delays GA | High | Medium | Tiered delivery; frameworks and conformance kits first; long-tail items as P3 plugins after GA | 8 |
| R-08 | Tenant isolation defect | Low | Critical | Two enforcement layers, generated authorization tests for every endpoint, isolation suite in every pipeline run, external test before GA | 1, all |
| R-09 | Checkpoint format changes strand suspended runs across upgrades | Medium | High | Versioned checkpoint envelopes, upgrade test with suspended runs, documented drain procedure | 6 |
| R-10 | Prompt injection through documents or tool results causes unintended actions | Medium | High | Data/instruction separation, side-effect tools gated by approval, least-privilege tool credentials, red-team fixtures in CI | 6, 7 |
| R-11 | Native dependencies (PDF rendering, ONNX runtime) cause instability or platform gaps | Medium | Medium | Out-of-process parser host, per-platform CI matrix, pure-managed fallback for text PDFs | 5 |
| R-12 | Evaluation suite is unrepresentative, giving false confidence | Medium | Medium | Mixed public and synthetic sets, per-domain subsets, periodic refresh, human spot checks each release | 4 |

## 6. Open questions

| # | Question | Needed by | Default if unanswered |
|---|---|---|---|
| Q1 | Final product name and branding. **Resolved 2026-11-24:** the product is named Prism-RAG | — | — |
| Q2 | Which model families are officially supported and gate the quality targets? | R1 | OpenAI-family and one open-weight family served locally |
| Q3 | Is a hosted (multi-customer) service in scope, or self-hosted only? | R3 | Self-hosted; multi-workspace isolation built regardless |
| Q4 | Which identity providers must be validated for GA? | R3 | Microsoft Entra ID and generic OIDC |
| Q5 | Required languages for the interface at GA | R3 | English, German, French, Spanish, Simplified Chinese |
| Q6 | GPU support for layout models | R2 | CPU first; GPU execution provider as configuration |
| Q7 | Document-level access control from source permissions. **Resolved 2026-12-07:** enforced in R5 (FR-CON-011, WP-10.2): a document's source principals are mapped to users and groups and filter every entry point of retrieval | — | — |
| Q8 | Is the migration toolkit required, and for which source version? | R5 | Not built until a customer need is confirmed |
| Q9 | Preferred specialised search store for the standard profile | R2 | Qdrant and Elasticsearch plugins both delivered; documentation recommends by workload |
| Q10 | Licence under which the product itself is released. **Resolved 2026-11-24:** Apache License 2.0, the repository's `LICENSE` file | — | — |
