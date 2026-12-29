# 11 — Traceability, Test Strategy and Plan

Which design satisfies which requirement, what of the existing code stays, how the product is tested, and in what order the work is done. The work packages are those of the [change document](../../../../design/design-changes/prism-rag-changes.md), section 10, phases K0 to K7; this document maps them to requirements and designs.

## 1. Requirements to design

| Requirements | Design | Low-level design | Phase |
|---|---|---|---|
| RAG-KNW-1 to -9 | 02; 05 §8 | L02, L03 | Exists; K4.2 for the pins |
| RAG-SRC-1 to -6 | 05 §7 | L05 §8 | Exists |
| RAG-ING-1 to -10 | 05 §1 to §3, §6 | L05 | K3.1, K4.2 |
| RAG-PRS-1 to -5 | 05 §4 | L05 §4 | Exists |
| RAG-CHK-1 to -5 | 05 §5 | L05 §5 | Exists; K4.4 for skills as prompts |
| RAG-TPL-1 to -10 | 04 §2, §3, §5 to §7, §10 | L04 | K4.1, K4.2, K4.7 |
| RAG-XTR-1 to -8 | 04 §4 | L06 §1 to §3 | K4.5, K4.6 |
| RAG-SKL-1 to -6 | 04 §8 | L06 §5 | K4.4 |
| RAG-FUN-1 to -4 | 04 §9; 03 §2.1 | L06 §4 | K4.3 |
| RAG-CMP-1 to -6 | 06 §1, §2.4 | L07 §1, §2 | Exists; K4.6; K5.4 for access |
| RAG-GRF-1 to -5 | 06 §2 | L07 §3, §4 | K5.4, K5.5 |
| RAG-RET-1 to -6 | 07 §2, §3 | L08 §1, §2 | Exists; K5.1 |
| RAG-RET-7 to -15 | 07 §4, §7 | L08 §3 to §7 | K5.1, K5.3 to K5.6 |
| RAG-ANS-1 to -8 | 07 §5 | L08 §8, §9 | K5.2, K5.3 |
| RAG-MEM-1 to -5 | 06 §4 | L07 §5 | Exists; K4.6, K6.2 |
| RAG-EVL-1 to -4 | 07 §6 | L08 §10 | Exists; K5.7 |
| RAG-ACC-1 to -7 | 08 §1 to §3 | L09 §1 to §4 | K1.4, K6.1 |
| RAG-API-1 to -9 | 09 §1 to §6 | L10 | K6.2, K6.3 |
| RAG-OPS-1 to -6 | 08 §8, §10; 09 §9; 05 §9 | L09 §7, §9; L11 | K1.5, K6.4 |
| RAG-HST-1 to -7 | 03 §3; 08 §9; 09 §5, §7 | L01 §6; L09 §8; L11 §2 | K1.5, K2.1, K5.6 |
| RAG-ORG-1 to -5 | Section 2 below | — | K0.1, K1, K4.2, K5.2 |
| RAG-PLT-1 to -10 | 01 §3, §6, §7; 03 §4, §6 | L11 | K0, K1.1, K2.2, K3.2, K7 |
| RAG-PERF, RAG-SCALE | 07 §8; 05 §2 | L08 §11; L05 §9 | K7.4 |
| RAG-QUAL-1 to -8 | 07 §6 | L08 §10 | K5.3, K5.5, K5.7, K7.4 |
| RAG-REL-1 to -5 | 05 §2, §6; 09 §10 | L05 §3; L11 | K3.1 |
| RAG-SEC-1 to -7 | 08 | L09 | K1.4, K6.1 |
| RAG-MNT, RAG-OBS | Section 3 below; 09 §11 | L11 §5 | Throughout |

Every Must requirement has a design section here and a test in section 3 or in its work package.

## 2. The existing code

Lines are of the reading of 2026-12-24.

| Part of `products/Prism-RAG` | Lines | Disposition |
|---|---|---|
| Modules Knowledge, Retrieval, Memory, Connectors, Compilation | 24,300 | Stay, with the changes of documents 02 and 06 to 08 |
| Module Ingestion | 6,700 | Stays; `Pipeline/*` and `Application/Pipelines.cs` are replaced by the stage runner and templates |
| Plugins: parsing, chunking, enrichment, compilation, analysis, search, storage, scanning, connectors, web search | 34,500 | Stay |
| Plugin `Tools.Retrieval` | 1,000 | Its operations move into the Retrieval module as the toolset. The plugin shell goes |
| Queue, cache and secret plugins | 5,400 | Stay |
| `PrismRag.Abstractions`, `Infrastructure`, `SharedKernel`, `Plugins.Sdk` | 22,300 | Stay, less the ports that leave and the references to Identity, Platform and Models contracts |
| `PrismRag.AI/Agents/Citations.cs` | 200 | To the Retrieval module |
| `PrismRag.AI/Context` | 700 | To `PrismAI.Agents.PrismRag` |
| Module Agents: skill spaces and their index | 600 | To the Templates module, as the skill library |
| Module Conversations: the completion service's budget, source formatting, generation and citation call | 700 of 5,900 | Rewritten into `IAnswerService`. The rest of the module goes to Prism AI Studio |
| Module Platform | 5,700 | About half stays: settings, limits, lifecycle, webhooks, status |
| Module Identity | 11,200 | Leaves. `api_keys` and `resource_grants`, with their code, become the Access module |
| Hosts Api, Worker, Migrator, ParserHost; Cli | 9,300 | Stay, trimmed |
| Everything else | — | Leaves or is deleted: [document 01](01-solution-structure-and-conventions.md), section 2 |

Differences between the platform's design documents and its code, found in the reading, which the baseline and the revised documents settle:

| Difference | Settled as |
|---|---|
| Enumerations have no check constraints, and their stored casing is mixed | Check constraints, lower case |
| `metadata_fields`, `tags`, `dataset_commits`, `dataset_commit_items` are designed and not built | Not in the schema. Metadata fields are part of a dataset's settings and of templates |
| `documents.active_generation` is 0, not null, before the first activation | As the code has it |
| The index's `kind` values differ from the design's list; `wiki` is designed and not indexed | The code's list, and `wiki` is added |
| Data source names are designed as unique and are not | A unique index in the baseline |
| The cache is evicted by age only | As the code has it |
| No export contributor for Memory, Connectors and Compilation | Added |
| Two shipped connectors declare capabilities the design does not list, and one designed parser plugin has no project | The catalogue is generated from the code, and the documents cite it |

## 3. Test strategy

The platform's test strategy (`docs/design/10-test-strategy-and-quality-gates.md` of the platform, at the tag `prism-rag-platform-fixed-point`) stays: its tiers, its gates, its evaluation harness. What follows is what changes.

### 3.1 Tiers

| Tier | What | With | State |
|---|---|---|---|
| Unit | Domain rules; the template engine (canonical form, inheritance, validation); functions; strategies' decisions | Nothing external | Stays; new subjects |
| Component | A module with its stores | PostgreSQL in a container; `PrismAI.Gateway.Testing` as every model | Changed: the gateway's testing package replaces the platform's model fakes |
| Conformance | Each provider against the kit of its port | The kits | Stays; two new kits |
| Integration | Ingestion of the fixture files end to end; retrieval over the fixture corpus | The whole host in a container | Stays |
| Evaluation | Retrieval and answer quality on the evaluation suites | Recorded model sessions, replayed | Stays; a baseline for each strategy |
| Load | The performance and scale requirements | A simulated model behind the gateway | Stays |
| Security | Isolation, access on every route and tool, injection, the outbound guard's vectors, secret leaks | — | Stays; the injection corpus grows to extraction and grading |

### 3.2 Tests that hold the architecture

| Test | Holds |
|---|---|
| `NoAgentFrameworkTests` | RAG-PLT-1: no project references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow |
| `NoProviderClientTests` | RAG-PLT-2: no project constructs a provider's model client |
| `ModuleGraphTests` | The nine modules reference one another only through contracts, in the graph of document 01 |
| `InfrastructureIndependenceTests` | `PrismRag.Infrastructure` references no module's contracts |
| `SearchOnlyThroughRetrievalTests` | Only the Retrieval module calls `ISearchIndex.SearchAsync`, save Memory for its own collections |
| `AloneTests` | RAG-PLT-4: the integration suite passes with no host interface supplied beyond the gateway |
| `TenantColumnTests` | Every tenant-owned table has `tenant_id` and forced row-level security |

### 3.3 Parity

Because code is replaced and not only kept, four parities are release criteria.

| Test | Compares |
|---|---|
| `BuiltInTemplateParityTests` | For each of the thirteen kinds: the chunks from the built-in template with the chunks the platform's pipeline gave on the same fixture, by identifier and text |
| `MetadataExtractionParityTests` | `builtin/metadata-fields` with the metadata enricher |
| `AnswerCitationParityTests` | The citations of `POST /answers` with those of the platform's completion service, for the same sources and the same recorded model output |
| `ToolsetParityTests` | Each published tool with the agentic tool of the same name |

The expected values are recorded from the platform at the fixed point (the tag of work package K0.1) and committed as fixtures.

### 3.4 Gates

| Gate | Threshold | State |
|---|---|---|
| Coverage | 85 % lines and 75 % branches overall; 95 % and 90 % for contracts and the core; 80 % and 70 % for plugins | Stays |
| Mutation | 70 % to pass, 80 % as the target | Stays |
| Conformance | Every kit on every shipped provider | Stays |
| Architecture | Section 3.2 | Changed |
| Retrieval quality | recall@10 ≥ 0.85, nDCG@10 ≥ 0.70 on the evaluation suite, and no fall of more than 0.02 from the baseline | Stays, for `hybrid` |
| Strategy measures | `graph`, `corrective` and `agentic` are measured against `hybrid` on their sets, and the result is recorded with the release. They gate only against their own baselines | New |
| API compatibility | No breaking difference from the last released description | New |
| The pipeline's time | The unit tier within 5 minutes, a pull request within 25 | Stays |

## 4. Plan

The work packages are in the change document. This is their order and what each phase delivers of this design.

| Phase | Delivers | Design | Engineer-weeks |
|---|---|---|---|
| K0 | The fixed point; .NET 11; the suite's names; PostgreSQL alone | 01; ADR-R11, ADR-R13 | 3 |
| K1 | The carve-out: `PrismRag.AI` split; experience modules gone; Access in place of Identity; Platform reduced; hosts trimmed | 01 §2; 08 | 8.5 |
| K2 | Models through Prism Gateway | ADR-R02; 03 §3 | 2.5 |
| K3 | The stage runner; no run host | 05 §2; ADR-R03 | 2.5 |
| K4 | Templates; functions; the skill library; extraction; compilation templates; test runs and the catalogue | 04 | 9.5 |
| K5 | The strategy port; answers; corrective; the graph's local mode; communities and the global mode; agentic through the host; evaluation by strategy | 06 §2; 07 | 9.5 |
| K6 | Callers; the missing routes; the published description and clients; lifecycle for a host | 08; 09 | 3 |
| K7 | One baseline; documents; deployment; the release | 02; 09 §8 | 3 |
| **Total** | | | **41.5** |

![Plan](images/plan-order.svg)

| Milestone | After | Shows |
|---|---|---|
| **A backend** | K3 | The solution holds nine modules, references no agent framework, takes every model from Prism Gateway, and ingests and retrieves as before |
| **Templated** | K4 | A team writes an ingestion template and an extraction template with a skill for its own documents, tries them on a sample, and pins them, with no code |
| **Four forms of RAG** | K5 | One request, four strategies, measured against each other on one evaluation set |

### 4.1 What moves into the baseline

The single migration of K7.1 is where these are done, once:

- The schema name `prism_rag`.
- `tenant_id character varying(64)` in place of `workspace_id uuid`, and `owner_subject text` in place of `owner_user_id uuid`. These two were made earlier, in place, by the migrations of C6.1 and C6.2 (schema 2.0 and 3.0); the baseline writes them as they now stand.
- Check constraints and lower-case values for every enumeration.
- The new tables of the Templates and Access modules, and `dataset_templates`.
- The removal of every table that left.
- The access summary on `artifacts`.

Until K7.1 the work packages add migrations in the ordinary way on top of the platform's, so that every phase leaves a running system.

As built in C7.1 ([phase C7](../implementation/08-phase-c7-baseline-and-release.md)): one migration `Baseline` for each of the ten contexts rather than a single file; the schema name `prism_rag` is deferred to when the database tiers run; the access summary on `artifacts` is not stored, since access to compiled knowledge is decided when it is read (C5.4). The rest is in, and [L02](../low-level-design/L02-database.md), section 1.1 lists where the baseline still differs from the sketches.

## 5. Risks of the plan

| Risk | Sign | Response |
|---|---|---|
| Parity fixtures cannot be recorded | The platform at the fixed point does not build or run its suites | K0.1 records them before anything else is touched |
| The tenant column's change is larger than a baseline | Code compares workspace identifiers as UUIDs in many places | `WorkspaceId` is a value type already. Its inner type changes in one place, and the compiler finds the rest |
| Templates lag the stage runner | K3 is done and datasets still carry `ParsingMode` | K3.1 runs the stage runner from `ParsingMode` first, through an adapter that K4.2 removes |
| A strategy does not earn its cost | The evaluation of K5.3 or K5.5 shows no gain | It ships off by default, or not at all: RAG-GRF-3 and RAG-RET-9 are Should |
| Prism-Agents' implementation of the agentic retriever is late | K5.6 has nothing to call | The port, the toolset and the refusal ship. The parity fixtures of the agentic suites wait in Prism-Agents' own plan |
