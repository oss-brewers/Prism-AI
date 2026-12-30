# Prism-RAG: Low-Level Technical Design

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. The code in `products/Prism-RAG` is the platform as built; these documents specify the context layer it becomes. **On 2026-12-30:** the owner decided the change before any release (the request of 2026-12-26 to build it), and it is built: all 58 work packages of the [plan](../implementation/STATUS.md) are done. Nothing is released; the first release of Prism-RAG will be the context layer, and the platform as first built is kept, unreleased, under the tag `prism-rag-platform-fixed-point` |
| Date | 2026-12-24 |
| Implements | [Design](../design/README.md) documents 01 to 11, which satisfy the [system requirements](../product/requirements/system-requirements.md) |
| Rests on | The source of Prism-RAG as read on 2026-12-24: the ports of `PrismRag.Abstractions`, the modules' contracts, the entity configurations and migrations; and the contracts of Prism Gateway. Nothing was built or run |

The design documents say what Prism-RAG is made of and why. These say exactly how: the types, the tables, the index schema, the algorithms, the wire formats and the failure handling that a work package is written from. Where the two differ in a detail, this set is the later one.

## The documents

| # | Document | Specifies |
|---|---|---|
| L01 | [Contracts](L01-contracts.md) | The ports that stay, the two new ports, the host interfaces, the services other code calls, the principal |
| L02 | [Database](L02-database.md) | The database of the baseline (C7.1): every table with its columns, constraints, indexes and row-level security, and where the baseline as built differs from the sketches |
| L03 | [Search index and storage](L03-search-index-and-storage.md) | Collections, the record schema, identifiers, the generation protocol, the filter model, blob keys, caches |
| L04 | [Template engine](L04-template-engine.md) | The template document by kind (the ontology and profile kinds of draft 0.2 included), canonical form and identity, inheritance, references, the validation rules with their codes, the life cycle |
| L05 | [Ingestion](L05-ingestion.md) | The stage runner, stage keys, each stage, the worker, progress, retries, the parser host, synchronisation |
| L06 | [Extraction, functions and skills](L06-extraction-functions-and-skills.md) | The extract stage step by step, the function port and each built-in function, the skill library |
| L07 | [Compilation, graph and memory](L07-compilation-graph-and-memory.md) | Compile runs, the graph's merge, entity records, communities, access to compiled knowledge, memory |
| L08 | [Retrieval, strategies and answers](L08-retrieval-strategies-and-answers.md) | Resolving a request, the pipeline as a service, each strategy's algorithm, the answer service, citations, the toolset, evaluation |
| L09 | [Access and security](L09-access-and-security.md) | The principal, keys, the authoriser, the access filter, tenancy plumbing, the outbound guard, limits, audit, erasure |
| L10 | [API contracts](L10-api-contracts.md) | Request and response shapes, event payloads, MCP tools, the error catalogue |
| L11 | [Hosting and operations](L11-hosting-and-operations.md) | Options, composition, roles and background work, health, telemetry, migrations, deployment |

## Conventions

- C# is shown as signatures and records. Bodies are given where the algorithm is the specification.
- *Stays* marks a type, table or behaviour of the existing code that is kept as it is; its members are the code's. *Changed* marks one that is altered, and the text says how. *New* marks one to write.
- A type of Prism Gateway is written with its namespace on first use (`Prism.Gateway.IModelGateway`). Its members are as its source had them on 2026-12-24.
- In code the tenant is `TenantId`, a string of 1 to 64 characters of `[A-Za-z0-9._-]` (L01, section 1); the platform's `WorkspaceId`, a UUID, is gone (C6.1). Owners and actors are subjects, strings of 1 to 200 characters (C6.2).
- SQL is PostgreSQL. Every statement that touches a tenant's rows runs with the tenant's session setting (L02, section 2).
- Times are UTC. Durations in JSON are ISO 8601. Identifiers are UUID version 7 unless a column says otherwise.
- Error codes are stable strings (L10, section 7).
- An algorithm of the existing code that is not changed is named and referred to in the platform's design documents, not copied: the chunkers, query analysis, ranking, the citation stages, the layout pipeline.

## Differences from the code, settled here

Reading the code found places where the platform's design documents and its code differ, and places where the context layer needs the code to change shape. Each is settled in the document named.

| Topic | In the code today | In this design | Where |
|---|---|---|---|
| The tenant | `workspace_id uuid`, a row of `workspaces` | `tenant_id character varying(64)`, opaque (built in C6.1, schema 2.0) | L02 §2 |
| An owner | `owner_user_id uuid` | `owner_subject text` (built in C6.2, schema 3.0) | L02 |
| Row-level security settings | `prismrag.workspace_id`, `prismrag.scope`; policy `workspace_isolation` | `prism.tenant_id`, `prism.system_scope`, behind one constant; policy `tenant_isolation`, forced (built in C6.1) | L02 §2 |
| Enumerations | No check constraints; mixed casing | Check constraints; lower case | L02 §1 |
| A dataset's ingestion settings | `parsing_mode jsonb` | Rows of `dataset_templates` | L02 §3 |
| An ingestion run's definition | `pipeline_ref`, `workflow_run_id` | `template_version_id`, `config_hash` | L02 §5 |
| Stages of a run | `begin`, `parse`, `chunk`, `enrich`, `compile`, `index` | `parse`, `chunk`, `enrich`, `extract`, `compile`, `embed`, `index` | L05 §2 |
| Index kinds | No `wiki`, `entity`, `community` | Added | L03 §2 |
| `acl_principals` | `user:<guid>`, `group:<guid>` | `user:<subject>`, `group:<group>` | L03 §2; L09 §4 |
| A model reference | `model@instance@provider` | A route, a default, or `connection/model` | L01 §5 |
| Artifacts' access | None | An access summary | L07 §4 |
