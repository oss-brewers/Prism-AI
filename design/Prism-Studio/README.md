# Prism AI Studio

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. No code of the product exists yet |
| Date | 2026-12-24 |

Prism AI Studio is the top layer of the Prism AI suite: the place where a person builds a complete AI solution without writing code. On a visual canvas they design agents, teams of agents, the flows that orchestrate them and, when the solution needs one, a context layer. Studio publishes what was designed onto the other products, serves it as an app, and operates it.

It stitches the suite together. It creates workspaces, and sets up their models (Prism Gateway), agents, tools and sandboxes (Prism-Agents), durable runs and approvals (Prism AI Workflow), and context layers (Prism-RAG). A solution is complete with or without a context layer.

| Document | Read it for |
|---|---|
| [System requirements](product/requirements/system-requirements.md) | What the product does, for whom, and how well; what it needs of the other products |
| [Architecture](architecture/prism-studio-architecture.md) | The system view: its three parts, how a drawing becomes a run, deployment, trust, seams |
| [Design](design/README.md) | What the product is made of and why, in eleven documents |
| [Low-level technical design](low-level-design/README.md) | What to implement from: types, the database schema, algorithms, wire formats and failure handling, in eleven documents |
| [Implementation plan](implementation/README.md) | How it is built: 13 phases and 87 work packages, each with its code, its tests and its checks; the traceability matrix; the status of every package |
| [Changes to Prism-RAG](../design-changes/prism-rag-changes.md) | Where Studio's first version comes from: the experience that leaves Prism-RAG |

The code is to live in `products/Prism-Studio`. [`tools/prism-studio-plan.py`](../../tools/prism-studio-plan.py) checks the implementation plan and regenerates its matrix, and [`tools/prism-design-diagrams.py`](../../tools/prism-design-diagrams.py) renders the figures: their sources are the `.mmd` files beside the SVGs in each `images` folder.
