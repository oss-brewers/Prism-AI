# 03 — Non-Functional Requirements

Every requirement here is measurable and has a named verification method. Targets apply to the **standard deployment profile** on the **reference hardware** unless stated otherwise.

**Reference hardware.** API host: 4 vCPU, 8 GiB. Worker host: 8 vCPU, 16 GiB, no GPU. PostgreSQL: 4 vCPU, 16 GiB, SSD. Model latency is excluded from platform targets by measuring against a simulated model endpoint with fixed latency.

**Reference corpus.** 10,000 documents, 2 million chunks, 1,024-dimension vectors, mixed PDF/Office/HTML, in one workspace; plus a 50-workspace multi-tenant variant of 40,000 chunks each.

---

## 1. Performance (NFR-PERF)

| ID | Requirement | Target | Verification |
|---|---|---|---|
| NFR-PERF-001 | Hybrid retrieval latency, 64 candidates, no reranker, reference corpus | p50 ≤ 150 ms, p95 ≤ 400 ms, p99 ≤ 800 ms | Load test |
| NFR-PERF-002 | Platform overhead before the first model token in Naive chat (query analysis, retrieval, context assembly) | p95 ≤ 600 ms | Load test with simulated model |
| NFR-PERF-003 | Time to first token end to end with a model whose first token arrives in 800 ms | p95 ≤ 2.5 s | Load test |
| NFR-PERF-004 | Streaming relay overhead per token | ≤ 5 ms p95 added latency | Benchmark |
| NFR-PERF-005 | Management API (CRUD) latency | p95 ≤ 200 ms | Load test |
| NFR-PERF-010 | Ingestion throughput, plain-text PDF, General template, one worker | ≥ 60 pages/min excluding embedding latency | Benchmark job |
| NFR-PERF-011 | Ingestion throughput, layout-aware PDF on CPU, one worker | ≥ 6 pages/min scanned; ≥ 20 pages/min digital | Benchmark job |
| NFR-PERF-012 | Upload of a 1 GiB file | Completes with API host memory growth ≤ 64 MiB | Memory test |
| NFR-PERF-013 | Embedding stage efficiency | ≥ 90 % of the provider's allowed token rate is used when a backlog exists | Simulated rate-limited provider |
| NFR-PERF-020 | Canvas editor interactivity with 100 nodes and 150 edges | Drag and pan ≥ 30 frames/s on a mid-range laptop; open in ≤ 2 s | UI performance test |
| NFR-PERF-021 | Web UI initial load on a 10 Mbit/s connection, cold cache | ≤ 5 s to interactive; ≤ 1.5 s warm | Browser test |
| NFR-PERF-022 | Chunk viewer with a 500-page PDF | First page and chunk list visible in ≤ 2 s; pages load lazily | Browser test |

## 2. Scalability and capacity (NFR-SCALE)

| ID | Requirement | Target | Verification |
|---|---|---|---|
| NFR-SCALE-001 | API hosts are stateless and scale horizontally | Linear throughput to 8 instances within 15 % | Load test |
| NFR-SCALE-002 | Workers scale horizontally per role (ingestion, compilation, sync, channels, runs) | Queue drain rate scales linearly to 16 workers within 20 % | Load test |
| NFR-SCALE-003 | Corpus size per deployment, specialised search store | 100 million chunks with NFR-PERF-001 targets relaxed by ≤ 2× | Scale test |
| NFR-SCALE-004 | Corpus size, PostgreSQL as search store | 5 million chunks within NFR-PERF-001 targets | Scale test |
| NFR-SCALE-005 | Tenancy | 10,000 workspaces in one deployment without per-workspace infrastructure objects that exhaust store limits | Scale test |
| NFR-SCALE-006 | Concurrent streaming chat sessions per API host | ≥ 1,000 open streams | Soak test |
| NFR-SCALE-007 | Concurrent suspended agent runs | ≥ 1,000,000 with no compute held | Storage-only test |
| NFR-SCALE-008 | Fairness | Under saturation each active workspace receives at least 1/(2N) of worker capacity for N active workspaces | Queue simulation |
| NFR-SCALE-009 | Backpressure | Ingestion and API hosts stay within memory limits under a 10× burst; excess work queues or is rejected with 429 and `Retry-After` | Burst test |

## 3. Availability and resilience (NFR-AVAIL)

| ID | Requirement | Target | Verification |
|---|---|---|---|
| NFR-AVAIL-001 | Service availability, scale profile, excluding provider outages | 99.9 % monthly | Operations SLO |
| NFR-AVAIL-002 | No single platform host is a point of failure | Any one API or worker instance can be killed without failed committed work | Chaos test |
| NFR-AVAIL-003 | Durable work is never lost | Queued and running ingestion, compilation, sync and agent runs resume after host loss; at-least-once execution with idempotent effects | Chaos test |
| NFR-AVAIL-004 | Rolling upgrade within a minor version | Zero failed user requests beyond in-flight streams, which end cleanly with a resumable event id | Upgrade test |
| NFR-AVAIL-005 | Graceful shutdown | Hosts stop accepting work, finish or checkpoint in-flight work within 30 s | Shutdown test |
| NFR-AVAIL-006 | Dependency failure isolation | Loss of the search store degrades search only; loss of a model provider degrades features using it; management APIs keep working | Fault injection |
| NFR-AVAIL-007 | Recovery objectives with documented backup | RPO ≤ 15 min, RTO ≤ 2 h | Restore drill |
| NFR-AVAIL-008 | Health endpoints | Separate liveness and readiness; readiness reflects required dependencies | Contract test |
| NFR-AVAIL-009 | Poison work handling | Work failing after the retry limit goes to a dead-letter store with its error and can be re-driven | Fault injection |

## 4. Security (NFR-SEC)

| ID | Requirement | Verification |
|---|---|---|
| NFR-SEC-001 | **Tenant isolation**: every data access is scoped to a workspace by the platform; isolation is enforced in at least two independent layers (application query scoping and database row-level security), and in the search store by mandatory workspace filter. | Isolation suite: every endpoint tried with another workspace's ids returns 404/403; direct store queries without scope fail |
| NFR-SEC-002 | Authentication uses standard protocols (cookie sessions with anti-forgery for the UI, OAuth 2.0 / OIDC, API keys as bearer tokens). No custom cryptography. | Design review, protocol tests |
| NFR-SEC-003 | Authorization is policy-based and checked server-side on every request, including streaming and download endpoints. Object identifiers are never sufficient to gain access. | Authorization matrix tests generated from the role matrix |
| NFR-SEC-004 | Secrets (model keys, connector credentials, tool credentials, webhook secrets) are encrypted at rest with keys held outside the database, support key rotation, and are never returned or logged. | Storage inspection test, log scrubbing test |
| NFR-SEC-005 | API keys and embed tokens are stored hashed; comparison is constant-time. | Unit test |
| NFR-SEC-006 | Transport security: TLS 1.2+ for all external traffic; internal traffic encryptable; HSTS enabled in production. | Configuration test |
| NFR-SEC-007 | Input handling: request size limits, upload type validation by content sniffing, archive and image bomb protection, safe filename handling, parameterised queries only. | Fuzz and negative tests |
| NFR-SEC-008 | Output handling: model output and document content are treated as untrusted; rendered HTML is sanitised; links are marked external. | XSS test set |
| NFR-SEC-009 | **Prompt-injection containment**: retrieved content and tool results are delimited as data; tools with side effects require explicit configuration and may require approval; an agent cannot access credentials, other workspaces or platform internals through any tool. | Red-team fixture suite |
| NFR-SEC-010 | Server-side request forgery protection on every outbound fetch initiated by user-controlled input (tools, connectors, URL ingestion, webhooks, MCP). | SSRF test set |
| NFR-SEC-011 | Code execution is isolated: no host filesystem, no platform network, no secrets, resource-limited, run as non-root. | Sandbox escape test set |
| NFR-SEC-012 | Rate limiting per identity and per workspace on authentication, management and inference endpoints. | Load test |
| NFR-SEC-013 | Supply chain: locked dependencies, vulnerability scanning of packages and container images on every build, software bill of materials published per release, signed images. | CI evidence |
| NFR-SEC-014 | Dynamically loaded plugins are restricted to an operator allow-list verified by strong name or hash. | Plugin loader test |
| NFR-SEC-015 | Secure defaults: no default credentials, registration closed unless enabled, debug endpoints off, verbose errors off, CORS deny-by-default. | Configuration test |
| NFR-SEC-016 | Security audit trail is append-only and tamper-evident. | Audit test |
| NFR-SEC-017 | An independent penetration test is completed with no open high or critical finding before GA. | Report |

## 5. Privacy and compliance (NFR-PRIV)

| ID | Requirement | Verification |
|---|---|---|
| NFR-PRIV-001 | Data residency: all customer content stays in customer-controlled stores; the platform sends content only to configured model, parser and tool endpoints. | Egress inventory test |
| NFR-PRIV-002 | Telemetry excludes content by default; capturing prompts and completions in traces is an explicit opt-in per deployment and per workspace. | Telemetry inspection test |
| NFR-PRIV-003 | Right to erasure: deleting a user, document, dataset or workspace removes derived data (chunks, vectors, artifacts, caches, memories, conversation content) within 24 hours; backups age out per retention policy. | Deletion completeness test |
| NFR-PRIV-004 | Export: a workspace's content and configuration can be exported in documented formats. | Export test |
| NFR-PRIV-005 | Optional redaction hook can mask configured patterns (for example personal identifiers) before content is sent to a model or written to logs. | Redaction test |
| NFR-PRIV-006 | Product ships no usage beacon; any optional anonymous telemetry is off by default. | Egress inventory test |

## 6. Observability (NFR-OBS)

| ID | Requirement | Verification |
|---|---|---|
| NFR-OBS-001 | Traces, metrics and logs are emitted with OpenTelemetry and exportable over OTLP to any backend. | Integration test with a collector |
| NFR-OBS-002 | One trace spans a user action end to end: API request → retrieval steps → model calls → tool calls → workflow steps, across hosts and queues. | Trace-shape test |
| NFR-OBS-003 | Model calls follow the OpenTelemetry generative-AI semantic conventions (operation, model, token usage, latency). | Trace-shape test |
| NFR-OBS-004 | Metrics: request rate, latency and errors per endpoint; queue depth and age per queue; job duration per stage; model tokens, latency and errors per provider and model; retrieval latency and hit counts; cache hit rates. | Metrics inventory test |
| NFR-OBS-005 | Logs are structured, carry trace and workspace ids, and are free of secrets and, by default, of content. | Log inspection test |
| NFR-OBS-006 | Every ingestion run, sync run and agent run has a persisted, user-visible timeline independent of the telemetry backend. | Functional test |
| NFR-OBS-007 | Ready-made dashboards and alert rules for the metrics in NFR-OBS-004 ship with the deployment assets. | Asset review |

## 7. Answer and retrieval quality (NFR-QUAL)

Measured on the versioned **evaluation suite** (question sets with expected sources and reference answers over the fixture corpus), using a fixed judge model configuration.

| ID | Requirement | Target | Verification |
|---|---|---|---|
| NFR-QUAL-001 | Retrieval recall@10 | ≥ 0.85 | Evaluation run |
| NFR-QUAL-002 | Retrieval nDCG@10 | ≥ 0.70 | Evaluation run |
| NFR-QUAL-003 | Answer groundedness (statements supported by supplied passages) | ≥ 0.85 mean | Evaluation run |
| NFR-QUAL-004 | Citation precision (cited passage supports the sentence) | ≥ 0.90 | Evaluation run |
| NFR-QUAL-005 | Citation coverage (factual sentences carrying a citation) | ≥ 0.80 | Evaluation run |
| NFR-QUAL-006 | Unanswerable handling (declines when the corpus lacks the answer) | ≥ 0.90 | Evaluation run |
| NFR-QUAL-007 | Layout parsing: reading-order accuracy; table cell F1 | ≥ 0.95; ≥ 0.90 | Parser golden set |
| NFR-QUAL-008 | No regression: a change that lowers any quality metric by more than 0.02 absolute fails the quality gate unless explicitly accepted | Enforced | CI evaluation job |
| NFR-QUAL-009 | Agentic mode improves multi-hop accuracy over Naive mode on the multi-hop subset | ≥ +0.15 absolute | Evaluation run |

## 8. Maintainability and engineering quality (NFR-MNT)

| ID | Requirement | Target | Verification |
|---|---|---|---|
| NFR-MNT-001 | Automated test coverage, whole solution (generated code and migrations excluded) | ≥ 85 % line, ≥ 75 % branch | CI gate |
| NFR-MNT-002 | Coverage of core algorithm and domain projects (chunking, query analysis, fusion, ranking, citation, pipeline and canvas compilation, permission evaluation) | ≥ 95 % line, ≥ 90 % branch | CI gate |
| NFR-MNT-003 | Coverage of changed lines in a pull request | ≥ 90 % | CI gate |
| NFR-MNT-004 | Mutation score for core algorithm and domain projects | ≥ 70 % | Scheduled CI job |
| NFR-MNT-005 | Every plugin passes the conformance suite for each port it implements | 100 % | CI gate |
| NFR-MNT-006 | Module boundaries and dependency rules are enforced by automated architecture tests | 0 violations | CI gate |
| NFR-MNT-007 | Build is warning-free with analyzers and nullable reference types enabled; formatting is enforced | 0 warnings | CI gate |
| NFR-MNT-008 | Public API and plugin contracts have compatibility baselines; unintended breaking changes fail the build | Enforced | CI gate |
| NFR-MNT-009 | Test suite speed: unit tier ≤ 5 min; full pull-request pipeline ≤ 25 min | Met | CI metrics |
| NFR-MNT-010 | Flaky tests are quarantined within one working day and fixed or removed within five | Tracked | CI metrics |
| NFR-MNT-011 | All behaviour-changing configuration is documented with default, range and effect, generated from the options types | 100 % | Docs build check |

## 9. Portability and deployment (NFR-PORT)

| ID | Requirement | Verification |
|---|---|---|
| NFR-PORT-001 | Server platforms: Linux x64 and arm64 containers. Development on Windows, macOS and Linux. | CI matrix |
| NFR-PORT-002 | **Minimal profile**: one application container plus PostgreSQL; no other infrastructure required. | Deployment test |
| NFR-PORT-003 | **Standard profile**: API and worker containers, PostgreSQL, object storage, cache; optional specialised search store and message broker. | Deployment test |
| NFR-PORT-004 | **Scale profile**: Kubernetes with separately scaled worker roles, autoscaling on queue depth. | Deployment test |
| NFR-PORT-005 | Deployment assets ship with the product for Docker Compose (Minimal and Standard profiles) and Kubernetes (Scale profile), and are validated automatically against the application's configuration options. | Asset validation tests |
| NFR-PORT-006 | No mandatory dependency on any single cloud; managed services are usable through plugins. | Conformance runs on at least two clouds' storage plugins |
| NFR-PORT-007 | Offline operation: the platform runs without internet access when model endpoints are local; model assets for layout analysis are installable from an offline bundle. | Air-gapped deployment test |
| NFR-PORT-008 | Container images run as non-root with a read-only root filesystem and pass the image scan gate. | Image test |
| NFR-PORT-009 | Start-up to ready in ≤ 30 s on the reference hardware; layout models load lazily. | Start-up test |

## 10. Usability and accessibility (NFR-UX)

| ID | Requirement | Verification |
|---|---|---|
| NFR-UX-001 | Web UI meets WCAG 2.2 level AA: keyboard operability, focus visibility, contrast, labels, live regions for streaming text. | Automated audit plus manual review |
| NFR-UX-002 | Light and dark themes; respects system preference. | UI test |
| NFR-UX-003 | Responsive from 360 px width for chat and search; management screens from 1,024 px. | UI test |
| NFR-UX-004 | Every destructive action asks for confirmation and states its consequence; long operations show progress and can be cancelled where the platform supports it. | UX review checklist |
| NFR-UX-005 | Error messages say what happened and what to do next; they never expose stack traces or secrets. | UX review checklist |
| NFR-UX-006 | Localisation: all strings externalised; pluralisation and date/number formats follow the user's locale; right-to-left supported. | Pseudo-localisation test |
| NFR-UX-007 | Empty states guide the next action. | UX review checklist |

## 11. Compatibility (NFR-COMP)

| ID | Requirement | Verification |
|---|---|---|
| NFR-COMP-001 | API versions are supported for at least 12 months after a successor is released; deprecations are announced in responses and documentation. | Policy and contract tests |
| NFR-COMP-002 | Exported pipeline and agent documents declare a schema version; the platform imports every earlier supported version. | Import fixtures per version |
| NFR-COMP-003 | Persisted workflow checkpoints remain resumable across patch and minor upgrades; an incompatible change must provide a migration or a documented drain procedure. | Upgrade test with suspended runs |
| NFR-COMP-004 | Browsers: current and previous major versions of Chromium-based browsers, Firefox and Safari. | Browser matrix |
| NFR-COMP-005 | Search-store schema changes are applied by re-index jobs without taking search offline. | Upgrade test |
