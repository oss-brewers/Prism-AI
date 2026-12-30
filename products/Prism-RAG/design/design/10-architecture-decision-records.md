# 10 — Architecture Decision Records

The decisions that make Prism-RAG a context layer, with what was rejected. Identifiers start with `ADR-R`, so that they cannot be mistaken for the platform's own records (`ADR-001` to `ADR-028`, in its decision records (`docs/design/09-architecture-decision-records.md` of the platform, at the tag `prism-rag-platform-fixed-point`)), which stay in force except where a record here says it replaces one.

All are proposed to the owner with draft 0.1, except where a record says the owner decided. *On 2026-12-30: the records are built, all 58 work packages of the [plan](../implementation/STATUS.md) being done, and nothing is released.*

## ADR-R01 — Knowledge only

**Context.** Prism-RAG was built as a platform with a web client, a canvas, assistants, agents, channels, accounts, a model gateway, a run host and a sandbox. The suite has since built an owner for the gateway, the agent runtime and the run host. The owner decided on 2026-12-24 that Prism-RAG is purely the context and knowledge layer, and that the experience is a product of its own, Prism AI Studio.

**Decision.** Prism-RAG keeps what is about content: sources, ingestion, document intelligence, compiled knowledge, retrieval with citations, memory, and the procedure that configures them. Everything else is moved or deleted. Architecture tests fail the build on a reference to an agent framework or to a product above it.

**Consequences.** About 103,000 of 168,700 lines stay. Prism-RAG can be adopted by a team that wants a retrieval backend and nothing else. Capabilities that were reachable only through an assistant need entry points of their own (ADR-R07, ADR-R06).

**Rejected.** *Keep the experience and replace only the engine room.* It is draft 0.2 of the change document: Prism-RAG would stay the top of the suite, and a solution without documents would still need it installed.

## ADR-R02 — Models through Prism Gateway, and no other product in the core

**Context.** The platform's Models module is a gateway of its own. Prism Gateway was extracted from it and is built on `Microsoft.Extensions.AI` alone.

**Decision.** Every model is obtained from `IModelGateway`. The internal `IModelResolver` stays as the interface call sites use, implemented over the gateway. Prism-RAG holds no provider instance, no connection and no usage record. The core references the gateway's abstractions and `Microsoft.Extensions.AI`, and no other product of the suite.

**Consequences.** One ledger and one quota for a tenant, whichever product made the call. The dependency list of the core is that of the gateway plus one. Reranking, speech recognition and document recognition are not yet served by the gateway, and have interim homes (RAG-DEP-1, RAG-DEP-2).

**Rejected.** *A connection source that feeds the gateway from Prism-RAG's own tables.* It was needed while Prism-RAG had the screens that edit connections. It has none now.

**Replaces.** The platform's ADR-003, for where model access lives.

## ADR-R03 — Ingestion is a stage runner on the job queue

**Context.** The platform runs a pipeline as a canvas compiled to an Agent Framework workflow on a run host, and also stores every stage's result under a key of its inputs so that a repeated stage is skipped. The canvas leaves. Draft 0.2 of the change document made Prism AI Workflow the run host.

**Decision.** A run is a job with a lease. A stage runner executes the stages in order, skipping any whose result exists. There is no workflow, no checkpoint and no run host in Prism-RAG.

**Consequences.** The knowledge side no longer depends on Microsoft Agent Framework or on Prism AI Workflow. The five run tables that agents and ingestion shared are gone. A run resumes at a stage boundary, which is what it did in effect. Ingestion runs do not appear in Prism AI Workflow's console; they keep their own records and stream.

**Rejected.** *Host ingestion on Prism AI Workflow.* It adds a second copy of state (checkpoints beside stage results), a dependency on a framework version train, and a tenancy mapping, for a line of steps that never waits for a person. *Keep the built-in host.* It is the duplicate the suite set out to remove.

**Replaces.** The platform's ADR-028, and the suite's decision that Prism-RAG adopts Prism AI Workflow as its host. The owner has to confirm this (change document, section 9, decision 3).

## ADR-R04 — Templates are the configuration

**Context.** The same intent was written in five places: chunking templates, built-in pipelines, canvas pipelines, compilation template groups, and retrieval settings saved with an assistant. The owner decided that ingestion and extraction are templated.

**Decision.** One declarative, versioned document of four kinds: ingestion, extraction, compilation, retrieval. A published version is immutable and identified by its content. A template configures fixed stages and has no graph.

**Consequences.** Configuration is data that can be reviewed, compared, kept in version control and tested without a user interface. Prism AI Studio can draw a template without Prism-RAG knowing. What a template cannot express, a branch or a loop over stages, is not expressible in Prism-RAG at all.

**Rejected.** *Keep a small graph language for pipelines.* It is the canvas again, and needs a compiler and an engine. *Settings on the dataset, without versions.* A change could not be tried, compared or rolled back.

## ADR-R05 — Skills guide, functions clean

**Context.** An organisation's documents need extractions nobody shipped: the terms of its contracts, the fields of its forms. A model needs guidance for those, and its output needs cleaning. The platform has skill spaces for agents, and helper code buried in chunkers and compilers.

**Decision.** A skill is a folder of instructions and files in the Agent Skills form, stored and versioned, which a template names. A function is a named, versioned, deterministic and pure operation, which a template applies to a stage, a field or a result, and may offer to the extraction's model in a bounded number of rounds.

**Consequences.** An extraction is taught without code. The helpers have one implementation and a name. A model in Prism-RAG can call nothing with an effect, so prompt injection through a document has nothing to reach.

**Rejected.** *Let an extraction be an agent with tools.* It would be a second agent runtime, with approvals, budgets and a sandbox to rebuild. *Scripts in the core.* Code from a tenant runs only where a host supplies a sandbox.

## ADR-R06 — Strategies over one pipeline

**Context.** The target names four forms of RAG. The platform has one pipeline, a capped graph expansion, an agentic agent reachable only through chat, and no corrective retrieval.

**Decision.** A strategy is a port. It is given the pipeline as a service and may run it several times, within bounds. `hybrid`, `graph`, `corrective`, `agentic` and `sql` ship. Only the Retrieval module's pipeline calls the search index.

**Consequences.** Access lists, generations, scoring and the trace are the same in every strategy, and are tested once. A new form of retrieval is a plugin. `corrective` is a bounded graph of steps and needs no agent.

**Rejected.** *A pipeline for each strategy.* Four places to apply the access filter. *Strategies as agents.* Only one of them needs a loop that a model steers.

## ADR-R07 — A stateless answer

**Context.** Generation with citations lived in the Conversations module's completion service, bound to assistants and stored conversations, which leave. Without it a RAG backend returns passages only, and citation logic would have no caller in Prism-RAG.

**Decision.** `POST /answers` retrieves, generates and cites, and stores nothing. The caller sends the history. Instructions, the model and citation rules come from the retrieval template. `POST /citations:attribute` attributes a text the caller generated.

**Consequences.** A caller gets a cited answer in one call. An agent that writes its own answer still gets citations. The persona, the conversation and the screen belong to whoever calls.

**Rejected.** *Leave generation to callers entirely.* Budgeting sources into a context window, formatting them so that a model cites, and validating its markers are knowledge-layer logic, and every caller would rebuild them. *Keep conversations here.* They are an application's state.

## ADR-R08 — The caller brings its identity

**Context.** The platform's Identity module has accounts, sign-in, second factors, provisioning and workspaces: 17 tables and 11,000 lines. Every other component of the suite takes its tenant from the authenticated caller. Prism-RAG's tenant column is a UUID that points at its own workspace table.

**Decision.** A request carries a tenant and a principal from a token or a key. Prism-RAG stores keys and grants, and no user, session or workspace. The tenant is an opaque string, as in the other components. Document access lists stay, with principals as the token's strings and a host interface for mapping a source system's principals.

**Consequences.** Prism-RAG works behind any identity provider. Every table's tenant column changes type, which the single new baseline makes possible. A deployment whose source systems name users differently from its identity provider must supply a directory.

**Rejected.** *Keep a small user table.* It would be a second directory to keep in step with the real one. *Keep the UUID and a mapping table.* Every other component would need the mapping too.

## ADR-R09 — The host supplies the surroundings

**Context.** Four things the platform had inside itself now belong to a host or to another component: the audit trail, the agent that does agentic retrieval, the sandbox for scripts, and the directory of principals.

**Decision.** Each is a host interface in the abstractions, with a default. Two defaults are "absent": without an agentic retriever the strategy is refused; without a script runner a template that needs one cannot be published. Absence is reported at start-up and in the catalogue.

**Consequences.** Prism-RAG has no dependency on Prism-Agents, and gains agentic retrieval wherever Prism-Agents is present. Each product still works alone, with a clear message for what needs another.

**Rejected.** *An optional package of Prism-RAG that references Prism-Agents.* Prism-Agents already references Prism-RAG's client, so the two would refer to each other. The component that has the agent implements the interface.

## ADR-R10 — Ports, plugins and conformance kits stay

**Context.** The platform's first driver was that every external dependency and processing step is swappable.

**Decision.** The plugin model is kept as it is. Ports that served what left are removed. Two are added: retrieval strategies and functions.

**Consequences.** Nothing a plugin author learned is lost. The kits for the removed ports are published once, at the fixed point, for the components that took those ports.

**Rejected.** Nothing was seriously considered: the model is the part of the platform that the context layer needs most.

## ADR-R11 — PostgreSQL alone suffices

**Context.** The owner decided on 2026-12-23 that PostgreSQL is the SQL backend of the suite. The platform carries a MySQL migration path of 23,800 generated lines, and migrations for tables that leave.

**Decision.** PostgreSQL is the relational store, the default search store, the default queue and the lease provider. The MySQL path is removed. The migrations are replaced by one baseline for the schema `prism_rag`. As built in C7.1: one baseline migration for each context, at schema version 1.0, its tables in the connection's schema until the database tiers allow `prism_rag` to be taken ([L02](../low-level-design/L02-database.md), section 1.1).

**Consequences.** The Minimal profile is one container and PostgreSQL. The baseline is where the tenant column's type, the enumerations' constraints and casing, and the tables the code never used are settled.

**Rejected.** *Keep the migration history.* Nothing was released from it, and most of it creates tables that no longer exist.

## ADR-R12 — Compiled knowledge carries the access of its sources

**Context.** The platform's design lists a known gap: a dataset-level artifact has no access list, so a reader of a dataset sees knowledge compiled from documents they may not read. Entities and community reports as searchable records would make the gap larger.

**Decision.** An artifact carries the access of the documents it rests on. It is returned only where the caller may read them: an entity is filtered to the contributions the caller may read, and a community report is all or nothing.

**Consequences.** A caller with partial access sees a thinner graph and fewer reports. Compilation records sources precisely enough to decide. A change of a document's access patches the artifacts that rest on it.

**Rejected.** *Compile a graph for each group of readers.* The cost grows with the number of distinct access sets. *Leave the gap and document it.* A context layer's first promise is that it returns only what the caller may read.

## ADR-R13 — The first release is the context layer

**Context.** The simplification plan's first rule is that Prism-RAG 1.0 ships as built, and that no simplification touches it before release. Nothing has been released.

**Decision.** Proposed: the platform as built is tagged as the fixed point and not released as Prism-RAG. The first release under this name is the context layer.

**Consequences.** No released installation has to be migrated: no two model paths, no two hosts, no runs in flight, no audit chain to hand over, no upgrade migrations. The components that were extracted from the platform re-check against the tag.

**Rejected.** *Release the platform, then reshape it.* It would create exactly the obligations that the reshaping then has to honour for a release cycle.

**Needs.** The owner's decision: it reverses a rule the owner set. *Taken on 2026-12-26: the owner asked for this plan to be built, removing what is not the context layer.* *On 2026-12-30 the owner stated it as a decision taken before release: nothing has been released, the change is made in the code, the platform as built is kept under the tag `prism-rag-platform-fixed-point`, and the first release of Prism-RAG will be the context layer. The version 1.0.0 in the sources and the tag `v1.0.0` name the version being prepared.*

## ADR-R14 — Ontologies and profiles are template kinds

**Context.** The owner asked on 2026-12-26 for domain-specific RAG under a domain ontology, and for base profiles of RAG architectures that Prism AI Studio can surface and a user can customise. The template engine already gives versioning, identity, inheritance, validation, testing and export.

**Decision.** Two more template kinds: `ontology`, the entity and relation types of a domain, named by graph extraction and compilation; and `profile`, a whole architecture by reference with a parameter schema. Applying a profile creates and pins ordinary templates.

**Consequences.** No new store, life cycle or route family: the template routes serve both kinds. An ontology change recompiles incrementally because it is part of the compilation configuration. Studio renders a profile's parameters as a form from the schema.

**Rejected.** *An ontology inside each extraction template.* Several extractions and compilers share it, and it is versioned on its own. *Profiles as code in Studio.* The context layer would not be usable without Studio, and a profile could not be tried or exported here.
