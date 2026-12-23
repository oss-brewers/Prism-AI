# Implementation Status

**Date:** 2026-12-23 · Nothing has been started.

This file says where every work package of the [plan](README.md) stands. A work package is *Not started*, *In progress*, *In review* or *Done*. Whoever takes one sets its row, and adds a record under section 3 when it starts. A deviation from the plan or from the design is logged in section 4, and the plan or the design is corrected in the same change.

## 1. Summary

| Phase | Work packages | Engineer-weeks | Not started | In progress | In review | Done |
|---|---|---|---|---|---|---|
| 0 Foundations and proofs | 8 | 8 | 8 | 0 | 0 | 0 |
| 1 The runtime, in process | 13 | 18 | 13 | 0 | 0 | 0 |
| 2 Tools and guardrails | 10 | 12 | 10 | 0 | 0 | 0 |
| 3 Storage, tenancy and security | 11 | 16.5 | 11 | 0 | 0 | 0 |
| 4 Durable runs and people | 14 | 18.5 | 14 | 0 | 0 | 0 |
| 5 Context, memory and knowledge | 8 | 9.5 | 8 | 0 | 0 | 0 |
| 6 Sandbox and files | 10 | 13.5 | 10 | 0 | 0 | 0 |
| 7 Orchestration | 5 | 5.5 | 5 | 0 | 0 | 0 |
| 8 Observability, hosting and tooling | 10 | 13.5 | 10 | 0 | 0 | 0 |
| 9 Release | 7 | 8.5 | 7 | 0 | 0 | 0 |
| **Total** | **96** | **123.5** | **96** | **0** | **0** | **0** |

## 2. What must arrive from outside

| Name | What it is | State on 2026-12-23 |
|---|---|---|
| `GW-1.0` | A released Prism Gateway | Specified, not built |
| `RAG-1.0` | Prism-RAG 1.0 released | Built, in review; not released |
| `PW-1.29` | Prism AI Workflow on Agent Framework 1.29 | It pins 1.28.0 |
| `PW-PG` | Prism AI Workflow's PostgreSQL stores and messaging | Not built |
| `PW-ERASE` | Erasure in Prism AI Workflow's stores | Not built. No interim measure |

## 3. Work packages

### Phase 0 — Foundations and proofs

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 0.1 | Repository, solution and build files | S | — | Not started |
| 0.2 | The pipeline and its gates | M | 0.1 | Not started |
| 0.3 | Abstractions: errors, identifiers, options and composition | M | 0.1 | Not started |
| 0.4 | Architecture rules | S | 0.3 | Not started |
| 0.5 | The framework probe at Agent Framework 1.29 | M | 0.1 | Not started |
| 0.6 | The probe on Prism AI Workflow | L | 0.1 | Not started |
| 0.7 | The testing package, first slice | M | 0.3, GW-1.0 | Not started |
| 0.8 | Extraction spikes | M | 0.1, RAG-1.0 | Not started |

### Phase 1 — The runtime, in process

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 1.1 | Agent definition, builder and build-time checks | M | 0.3 | Not started |
| 1.2 | The catalogue, versions and the configuration hash | M | 1.1 | Not started |
| 1.3 | Store interfaces and the in-memory stores | L | 0.3 | Not started |
| 1.4 | Model access: the chain above Prism Gateway | L | 1.3, GW-1.0 | Not started |
| 1.5 | The stepper and the step journal | XL | 1.3, 1.4, 0.5 | Not started |
| 1.6 | Starting a run: the request, admission and idempotent start | M | 1.2, 1.3 | Not started |
| 1.7 | Limits, budgets and the reasons a run ends | M | 1.5 | Not started |
| 1.8 | The run-host port and the in-process host | L | 1.5 | Not started |
| 1.9 | Events, the streaming path and the result | M | 1.8 | Not started |
| 1.10 | Hooks | M | 1.5 | Not started |
| 1.11 | Structured output, inputs, parallel calls, cancellation and dry run | M | 1.5 | Not started |
| 1.12 | An agent as a framework agent, and governing one that exists | M | 1.8 | Not started |
| 1.13 | Reading and controlling runs | M | 1.8 | Not started |

### Phase 2 — Tools and guardrails

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 2.1 | The tool model and registration | M | 1.1 | Not started |
| 2.2 | The tool pipeline: screening | L | 2.1, 1.5 | Not started |
| 2.3 | The tool pipeline: execution | L | 2.2 | Not started |
| 2.4 | Results: limits, masking and storing | M | 2.3 | Not started |
| 2.5 | A tool set that changes | S | 2.1 | Not started |
| 2.6 | The outbound guard | M | 0.8 | Not started |
| 2.7 | The MCP client | L | 2.3, 2.6 | Not started |
| 2.8 | Guardrails | M | 2.2 | Not started |
| 2.9 | Built-in tools and tool packages | M | 2.3 | Not started |
| 2.10 | Calls that do not come from the model | S | 2.3 | Not started |

### Phase 3 — Storage, tenancy and security

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 3.1 | The PostgreSQL schema, migrations and roles | L | 1.3 | Not started |
| 3.2 | The PostgreSQL stores | XL | 3.1 | Not started |
| 3.3 | Tenants: resolution, settings and the narrowing rule | M | 1.6 | Not started |
| 3.4 | Quotas and admission under contention | M | 3.2, 3.3 | Not started |
| 3.5 | The tenant isolation suite | M | 3.2 | Not started |
| 3.6 | Authorisation and permissions | M | 1.13 | Not started |
| 3.7 | Secrets | S | 0.3 | Not started |
| 3.8 | The audit trail | L | 3.2, 0.8 | Not started |
| 3.9 | Redaction and encryption of content | L | 3.2 | Not started |
| 3.10 | A tenant's life: retention, deletion and export | L | 3.2, 3.8, PW-ERASE | Not started |
| 3.11 | The command-line tool: migrate, audit, retention, configuration | M | 3.1, 3.8 | Not started |

### Phase 4 — Durable runs and people

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 4.1 | The Prism AI Workflow host: embedding and the run graph | L | 1.8, 0.6, PW-1.29 | Not started |
| 4.2 | Start, status and the cursor | M | 4.1 | Not started |
| 4.3 | Events, the projection and lifecycle handlers | L | 4.2 | Not started |
| 4.4 | Leases, shutdown, suspension and failures | M | 4.2 | Not started |
| 4.5 | Agent versions on the host | S | 4.1, 1.2 | Not started |
| 4.6 | Approval policy and the approval request | M | 2.2 | Not started |
| 4.7 | Approvals on Prism AI Workflow | XL | 4.3, 4.6 | Not started |
| 4.8 | Who may decide; expiry, quorum and escalation | L | 4.7 | Not started |
| 4.9 | A tenant's approval policy | M | 4.7 | Not started |
| 4.10 | Questions to the user | S | 4.3, 2.9 | Not started |
| 4.11 | Approvals with the in-process host | S | 4.6, 1.8 | Not started |
| 4.12 | Tenancy on the host, and the isolation suite on its tables | M | 4.2, 3.5, PW-PG, PW-ERASE | Not started |
| 4.13 | Durability tests | L | 4.4, 4.7, 3.2 | Not started |
| 4.14 | An agent as a node of a business workflow | M | 4.7 | Not started |

### Phase 5 — Context, memory and knowledge

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 5.1 | Sessions and history | M | 1.5 | Not started |
| 5.2 | Context strategies and the integrity check | M | 5.1 | Not started |
| 5.3 | Context providers and their journal | M | 1.5 | Not started |
| 5.4 | Long-term memory | S | 5.3 | Not started |
| 5.5 | The Prism-RAG connection: the package, tenant configuration and identity | L | 5.3, 2.6, RAG-1.0 | Not started |
| 5.6 | The retrieval provider and the retrieval tools | L | 5.5, 2.3 | Not started |
| 5.7 | Sources and citations | M | 5.6 | Not started |
| 5.8 | Memory through Prism-RAG; telemetry and audit of retrieval | M | 5.6, 3.8 | Not started |

### Phase 6 — Sandbox and files

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 6.1 | The sandbox port, policy and isolation levels | M | 0.3 | Not started |
| 6.2 | The container provider | L | 6.1, 0.8 | Not started |
| 6.3 | Sessions, limits and the network | L | 6.2 | Not started |
| 6.4 | The file store | M | 3.2 | Not started |
| 6.5 | The remote provider and protocol 1.1 | L | 6.1, 2.6 | Not started |
| 6.6 | The executor service | M | 6.3, 6.5 | Not started |
| 6.7 | The default image | M | 6.2 | Not started |
| 6.8 | The code execution tool | M | 6.3, 6.4, 2.3 | Not started |
| 6.9 | Sandbox conformance and the escape set | L | 6.3, 6.6 | Not started |
| 6.10 | A provider's hosted tools | S | 2.2 | Not started |

### Phase 7 — Orchestration

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 7.1 | The tree: lineage, one budget, depth | M | 1.7 | Not started |
| 7.2 | Delegation | L | 7.1, 2.3 | Not started |
| 7.3 | Handoff | M | 7.1, 2.3 | Not started |
| 7.4 | Workflows of agents | S | 1.12 | Not started |
| 7.5 | Agents in other processes | M | 1.12 | Not started |

### Phase 8 — Observability, hosting and tooling

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 8.1 | Traces, metrics and logs | L | 1.9, 2.3 | Not started |
| 8.2 | Health checks | S | 3.2 | Not started |
| 8.3 | Reconstructing a step | M | 5.2, 3.2 | Not started |
| 8.4 | The server package | L | 4.8, 3.6 | Not started |
| 8.5 | The command-line tool: the rest | M | 3.11 | Not started |
| 8.6 | Record and replay, and the rest of the testing package | M | 0.7, 2.3 | Not started |
| 8.7 | The evaluation harness | L | 8.6 | Not started |
| 8.8 | Declarative agents | M | 1.1 | Not started |
| 8.9 | Samples and the quick start | M | 4.7, 5.6, 6.8 | Not started |
| 8.10 | Documentation | L | all of the above | Not started |

### Phase 9 — Release

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 9.1 | Performance on the reference deployment | L | 4.13, 3.2 | Not started |
| 9.2 | The conformance and platform matrix | M | 6.9, 3.5, 4.12 | Not started |
| 9.3 | Upgrade, rolling upgrade and restore | M | 4.13 | Not started |
| 9.4 | The security review and its tests | L | 3.5, 6.9, 2.6 | Not started |
| 9.5 | Parity with Prism-RAG | M | 0.8, all extractions | Not started |
| 9.6 | Release engineering | M | 0.2 | Not started |
| 9.7 | The release check | S | all | Not started |

## 4. Deviations

None yet. An entry gives the date, the work package, what the plan or the design said, what was done instead and why, and the change that corrected the document.
