# Prism-RAG

| | |
|---|---|
| Status | Draft 0.2. Prism-RAG's design, aligned with the Prism AI suite: the owner moved it into the product on 2026-12-26 and asked for it to be built. The platform's as-built documents were removed; they remain at the tag `prism-rag-platform-fixed-point`. Draft 0.2 adds domain ontologies and RAG profiles. **On 2026-12-30:** the design is built, all 58 work packages of the [plan](implementation/STATUS.md) being done, and nothing is released. The change into the context layer is a decision the owner took before any release, so the first release of Prism-RAG will be the context layer; the platform as first built is not released |
| Date | 2026-12-26 (draft 0.1: 2026-12-24) |

Prism-RAG is the context and knowledge layer of the Prism AI suite: the backend on which RAG, GraphRAG, agentic RAG and corrective RAG are built. It gets an organisation's content in, understands it under templates that name skills and supporting functions, and serves what it knows as passages, as a graph, as memory, or as a cited answer.

Two extensions make it a base to build on rather than a fixed product. A **domain ontology** names the entity and relation types of a domain, so that GraphRAG and extraction work in the domain's own vocabulary; built-in ontologies cover a general domain, organisations, legal texts and biomedicine. A **profile** names a whole RAG architecture (naive, hybrid, graph, corrective, agentic, structured, wiki) with the parameters a user may set, so that Prism AI Studio offers "start from GraphRAG" as a form and Prism-RAG creates and pins the templates. Both are template kinds: versioned, inheritable, validated, tried and exported like every template (ADR-R14).

It is a backend and nothing more. It has an API, an MCP server and clients, and no screen, no agent, no workflow, no model gateway and no user accounts. Every model comes from Prism Gateway. The experience that Prism-RAG was built with is now Prism AI Studio's.

| Document | Read it for |
|---|---|
| [System requirements](product/requirements/system-requirements.md) | What the product does, for whom, and how well; what it needs of the other components |
| [Architecture](architecture/prism-rag-architecture.md) | The system view: modules, the two pipelines, deployment, trust, seams |
| [Design](design/README.md) | What the product is made of and why, in eleven documents |
| [Low-level technical design](low-level-design/README.md) | What to implement from: contracts, the database schema, the index, algorithms, wire formats, in eleven documents |
| [Implementation plan](implementation/README.md) | How the existing code in `products/Prism-RAG` becomes this: 58 work packages in eight phases, with the files each starts from, its tests and its exit; the [status](implementation/STATUS.md) of each |
| [Changes to Prism-RAG](../../../design/design-changes/prism-rag-changes.md) | What leaves, what is added, and the work packages K0 to K7 |
| [Simplification plan](../../../design/design-changes/prism-suite-simplification-plan.md) | The suite's plan, which this set revises for Prism-RAG once the owner decides |
| [Prism AI Studio](../../../design/Prism-Studio/README.md) | Where the experience went |

The as-built documents stay the reference for what these do not change: the parsers, chunkers and indexer (`docs/design/05-ingestion-and-document-intelligence.md` of the platform, at the tag `prism-rag-platform-fixed-point`), the retrieval pipeline, ranking and citation stages (`docs/design/06-retrieval-and-rag.md` of the platform, at the tag `prism-rag-platform-fixed-point`), and the plugin model (`docs/design/03-plugin-architecture.md` of the platform, at the tag `prism-rag-platform-fixed-point`).

[`tools/prism-rag-plan.py`](../../../tools/prism-rag-plan.py) checks the implementation plan and regenerates its matrix, and [`tools/prism-design-diagrams.py`](../../../tools/prism-design-diagrams.py) renders the figures: their sources are the `.mmd` files beside the SVGs in each `images` folder.
