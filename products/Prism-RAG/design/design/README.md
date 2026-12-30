# Prism-RAG: Design

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. It designs Prism-RAG as the context and knowledge layer. The code in `products/Prism-RAG` is the platform as built; [document 11](11-traceability-test-strategy-and-plan.md) says what of it stays, what changes and what is new. **On 2026-12-30:** the owner decided the change before any release (the request of 2026-12-26 to build it), and it is built: all 58 work packages of the [plan](../implementation/STATUS.md) are done. Nothing is released; the first release of Prism-RAG will be the context layer, and the platform as first built is kept, unreleased, under the tag `prism-rag-platform-fixed-point` |
| Date | 2026-12-24 |
| Satisfies | [System requirements](../product/requirements/system-requirements.md), draft 0.1 |
| System view | [Architecture](../architecture/prism-rag-architecture.md) |
| Specification | [Low-level technical design](../low-level-design/README.md), documents L01 to L11 |
| Supersedes, when accepted | The documents in `products/Prism-RAG/docs/design`, for what they say about scope and structure. Their algorithms for parsing, chunking, ranking and citation stay the reference, and these documents point to them |

## The decisions that shape everything

Each is recorded in [document 10](10-architecture-decision-records.md).

1. **Knowledge only.** No screen, no agent, no run host, no model gateway, no accounts (ADR-R01).
2. **Models through Prism Gateway, and nothing else of the suite in the core** (ADR-R02).
3. **Ingestion is a stage runner on the job queue.** No workflow engine (ADR-R03).
4. **Templates are the configuration.** One versioned document of six kinds: ingestion, extraction, compilation, retrieval, ontology and profile (ADR-R04, ADR-R14).
5. **Skills guide, functions clean.** A skill is instructions and files; a function is deterministic and pure (ADR-R05).
6. **Strategies over one pipeline.** Hybrid, graph, corrective, agentic and SQL share recall, ranking and access (ADR-R06).
7. **A stateless answer.** Prism-RAG generates and cites, and keeps no conversation (ADR-R07).
8. **The caller brings its identity.** A tenant and a principal, with grants and document access lists here (ADR-R08).
9. **The host supplies the surroundings.** Audit, agentic retrieval and script running are host interfaces (ADR-R09).
10. **Ports, plugins and conformance kits stay** (ADR-R10).
11. **PostgreSQL alone suffices** (ADR-R11).
12. **Ontologies and profiles are template kinds.** A domain's vocabulary and a whole RAG architecture are versioned documents that templates name, and a user interface renders a profile's parameters as a form (ADR-R14).

## The documents

| # | Document | Answers |
|---|---|---|
| 01 | [Solution structure and conventions](01-solution-structure-and-conventions.md) | Which projects remain, what each may reference, how code is written |
| 02 | [Domain and data design](02-domain-and-data-design.md) | What is stored, where, and the rules of generations and records |
| 03 | [Ports and plugins](03-ports-and-plugins.md) | What can be swapped, how a plugin is written, which ship |
| 04 | [Templates, skills and functions](04-templates-skills-and-functions.md) | How ingestion, extraction, compilation and retrieval are configured |
| 05 | [Sources, ingestion and document intelligence](05-sources-ingestion-and-document-intelligence.md) | How content gets in and is understood |
| 06 | [Compiled knowledge and memory](06-compiled-knowledge-and-memory.md) | Artifacts, the graph, communities; memories |
| 07 | [Retrieval, strategies and answers](07-retrieval-strategies-and-answers.md) | How a question becomes evidence and a cited answer |
| 08 | [Access, tenancy and security](08-access-tenancy-and-security.md) | Who may read what, and what is done to stay safe |
| 09 | [API, hosting and operations](09-api-hosting-and-operations.md) | The interfaces, the hosts, limits, lifecycle, telemetry |
| 10 | [Architecture decision records](10-architecture-decision-records.md) | Why |
| 11 | [Traceability, test strategy and plan](11-traceability-test-strategy-and-plan.md) | Which design satisfies which requirement, how it is tested, and the order of work |

## Conventions of these documents

- *Stays* marks what exists in `products/Prism-RAG` and is kept. *Changed* marks what exists and is altered. *New* marks what is to be written. *Leaves* marks what goes to another component.
- A type, table or route named here that exists in the code has the code's name. One that is new is a proposal until its work package starts.
- An algorithm that the as-built design specifies and this set does not change is referred to, not repeated: the chunkers, query analysis, ranking, the citation stages, the layout pipeline.
- Requirement identifiers of this set start with `RAG-`. Identifiers of the as-built documents (`FR-`, `NFR-`, `ADR-nnn`, `WP-`) are quoted where a requirement or a decision continues one.
- The functional scope of the platform was derived by analysing an existing open-source platform. These documents, like the as-built ones, call it the reference implementation and never name it.
- Figures are Mermaid diagrams in the text. The documents are written in British English.
