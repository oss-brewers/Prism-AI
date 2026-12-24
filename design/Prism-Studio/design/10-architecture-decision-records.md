# 10 — Architecture Decision Records

Every significant decision of Prism AI Studio's design, with what was rejected. A record is rewritten when its decision is reversed, and the old choice moves under its rejected alternatives. Identifiers are stable and start with `ADR-S`.

All are proposed to the owner with draft 0.1, except where a record says the owner decided.

## ADR-S01 — Studio runs nothing

**Context.** Prism-RAG was a platform with an agent runtime, a run host, a model gateway and a sandbox of its own. The suite has since built one owner for each: Prism-Agents, Prism AI Workflow and Prism Gateway. A top layer that designs agents is the easiest place for a second copy of each to grow back.

**Decision.** Studio contains no agent loop, no durable run host, no model client, no retrieval and no sandbox. It designs, publishes, delivers and operates. An architecture test fails the build on a type that would be one of the five.

**Consequences.** An agent behaves the same when Studio designed it and when a developer wrote it. Studio can only offer what the components can do, so a gap in a component is a condition on that component (requirements, section 7.17), with an interim measure that is marked and temporary. Studio's test suite needs the components' testing packages.

**Rejected.** *Keep Prism-RAG's runtime inside Studio and adopt the components later.* It is the two-path plan that the Prism-RAG change document dropped: every feature would be built twice. *Let Studio call models directly for small things, such as a session's title.* A direct call is unmetered and unlimited; the model plane costs one line more.

## ADR-S02 — Publication is the only hand-over

**Context.** A builder edits continuously. A run must be reproducible, auditable and unaffected by an edit in progress.

**Decision.** A draft reaches a run only by publication, which compiles it to immutable artefacts and stores them in one transaction. A test run is a publication with an expiry. An app's live version is a pointer to a version.

**Consequences.** Any run can be opened with the exact design it ran. A rollback is a pointer change. Publishing is a deliberate act with a policy check, which is where governance attaches. There is no "edit in production".

**Rejected.** *Run the draft directly for tests.* Two code paths, and a test that does not test what will be published. *Mutable published designs with a change log.* A run in flight would change under itself.

## ADR-S03 — The components pull definitions

**Context.** Prism-Agents resolves an agent through `IAgentDefinitionSource`, and Prism AI Workflow a workflow through `IWorkflowDefinitionSource`. Both contracts say that a version never changes and that a source answers on every replica after a restart. Neither component has a route that registers a definition.

**Decision.** Studio implements both interfaces in a runtime pack that reads published artefacts from the store. Studio pushes nothing to those two components at publication.

**Consequences.** Publication is one database transaction, with no distributed step to fail half-way. A new replica of a runtime needs no warm-up and no replay of deployments. The runtime pack must be installed wherever agents and workflows run, and must be able to read Studio's artefacts.

**Rejected.** *Push definitions over HTTP at publication.* The routes do not exist; and a push must reach every replica and survive every restart, which is what the store already does. *Register definitions at start-up from files.* Start-up registrations cannot change without a restart, and are not per tenant.

## ADR-S04 — A plan is stored, and a definition is built from it

**Context.** `AgentDefinition` holds live objects (functions, guardrail instances) and is not a serialisable format. Prism-Agents' declarative form covers a subset: no guardrails, hooks, handoffs, delegates, output schema, sandbox policy or MCP. Prism AI Workflow's document format has no iteration, no workflow as a step and no agent node, while its compiled interface has all of them.

**Decision.** An artefact is a plan: JSON that Studio owns and versions (`prism.studio/agent/1`, `prism.studio/flow/1`). The runtime pack builds the live definition from it when a component asks: with `AgentBuilder` for an agent, and through the compiled workflow interface for a flow.

**Consequences.** Studio can express everything the components can run, not only what their declarative forms cover. Studio owns a format and its compatibility: a runtime pack keeps a builder for each plan version it supports. Two builds of one plan must be equal, which a test holds. A flow that happens to fit the document format can still be exported as one.

**Rejected.** *Emit Prism-Agents' declarative configuration and Prism AI Workflow documents.* Half of the canvas could not be published. *Emit Agent Framework's declarative format.* Its package was a release candidate at the pinned version, and Prism-Agents does not read it. *Generate C#.* It needs a build and a deployment for each publication, and is not "no code".

## ADR-S05 — One canvas document, four kinds

**Context.** Prism-RAG has one document format and one editor for two kinds, `agent` (a graph of steps) and `pipeline`. The suite architecture counts three workflow formats and asks for no fourth.

**Decision.** Studio keeps that format, at schema version 2.0, for four kinds: `agent`, `team`, `flow` and `context`. The kind `agent` of 1.0 becomes `flow` and `pipeline` becomes `context`; `agent` and `team` are new. The canvas document is an authoring format: no component reads it.

**Consequences.** One editor, one validator framework, one reference syntax and one catalogue mechanism serve everything a builder draws. The suite still has three workflow formats, of which this is the one that moved. The validator, not the format, keeps each kind to its shape.

**Rejected.** *A form, not a canvas, for an agent.* A team is drawn from agents, and a builder who sees an agent's tools and knowledge as connected things reads a team the same way. *A separate editor for context layers.* It would duplicate the palette, the panel and the checklist.

## ADR-S06 — A context layer is optional

**Context.** The owner decided that a solution is complete with or without a context layer.

**Decision.** Every use of Prism-RAG goes through one plane that may be absent. Three packages reference Prism-RAG (`Planes.Context`, `Nodes.Context`, and nothing else but the host), and no other package references them. Capabilities, not feature flags, decide what the palette, the validator and the client show. A test runs the whole of Studio without them.

**Consequences.** A deployment without Prism-RAG has no dormant code path that could fail. Adding Prism-RAG later is configuration. Citations are produced by a call that an app without knowledge never makes.

**Rejected.** *Always install Prism-RAG and leave it unused.* A second set of workers, a search index and migrations for a solution that has no documents. *A small built-in retrieval for simple cases.* It would be a second retrieval engine.

## ADR-S07 — Planes with two bindings

**Context.** The Minimal profile wants one process. A large deployment wants Prism Gateway as one point of egress and Prism-RAG as its own service. Each component has in-process interfaces and, optionally, an HTTP form.

**Decision.** Studio's modules call plane interfaces. Each plane has an in-process binding over the component's services and an HTTP binding over its routes, chosen by configuration, and held to one contract suite.

**Consequences.** Modules reference no component, which keeps the reference rules simple and the tests fast. The two bindings can differ only where a component's HTTP form lacks something: supplying definitions and writing audit records are in-process only, which is why the runtime pack is a package of its own.

**Rejected.** *HTTP only.* The Minimal profile would be four servers in one container talking to themselves. *In process only.* It forbids the Scale profile.

## ADR-S08 — Studio owns identity, and a workspace is the tenant

**Context.** Every component takes its tenant from the authenticated caller and authenticates nobody. Prism-RAG held accounts and workspaces because it was the platform.

**Decision.** The Identity module moves to Studio. A workspace's identifier is the tenant identifier of the suite contract. Studio's roles map to each component's permissions, and Studio implements each component's authoriser in the suite's host. A deployment with its own sign-in supplies an authentication scheme in its place.

**Consequences.** One sign-in and one membership decide access everywhere. The components stay usable without Studio, with a host's own identity. Studio becomes the place where a mistake in mapping roles would matter most, so the mapping is one table with a test against each component's permission list.

**Rejected.** *Leave identity in Prism-RAG.* A solution without a context layer would need Prism-RAG installed to sign in. *A separate identity product.* A sixth component for something an identity provider already is.

## ADR-S09 — The palette is data

**Context.** The moved client already takes its node kinds from the server. Prism-RAG's parsers, chunkers, enrichers, compilers, functions and strategies are plugins that a deployment may add to.

**Decision.** The client knows two node shapes and no node kind. The palette, each node's form, its ports and its outputs come from a catalogue assembled at run time from Studio's node pack, extension packages, Prism-RAG's catalogue routes and the workspace's own catalogue.

**Consequences.** A plugin added to a component appears on the canvas without a release of Studio. The few layout hints that depend on a kind are data of the catalogue. A node whose provider is absent is absent, and a design that names it says so in its checklist.

**Rejected.** *Node kinds compiled into the client.* Every new node would be a client release, and the client could offer what the deployment cannot run.

## ADR-S10 — Moved, not rewritten

**Context.** About 44,000 lines of C# and 42,000 of TypeScript in Prism-RAG are the experience: built, tested, in review. The suite's rule is to move code and not to rewrite it.

**Decision.** Version 1.0 starts from that code, moved with its tests and history, renamed in a separate commit, and then adapted: its model resolver becomes the model plane, its run service the run and agent planes, its workspace context Studio's own.

**Consequences.** The first version has a tested editor, chat, channels and identity. It also has Prism-RAG's assumptions, which [document 11](11-traceability-and-plan.md) lists with their replacements. The moved suites are the acceptance test of each adaptation.

**Rejected.** *Write Studio anew against the components.* Most of the effort would go into reaching what exists.

## ADR-S11 — Schedules and webhooks stay in Studio for now

**Context.** Prism AI Workflow owns triggers, and has domain-event triggers only. It ships no timer service, and refuses triggers on a definition that a source supplies. Prism-RAG has schedules and webhooks for agents, built.

**Decision.** In 1.0, schedules and webhooks are Studio's: moved tables, a leased scheduler, and an `AppRunner` that starts the run. They move to Prism AI Workflow when it has them.

**Consequences.** A second, small scheduler exists in the suite for a time. It holds no run state: it only starts runs, with an idempotency key, so moving it later changes who fires and nothing else.

**Rejected.** *Wait for Prism AI Workflow.* Two of the six kinds of app would be missing from 1.0.

## ADR-S12 — Two records of a conversation

**Context.** Prism-Agents keeps a session's history for the model. A person needs a transcript with citations, attachments and feedback, without tool calls and compaction.

**Decision.** Studio stores a transcript for display, written from the run's events. The model's history is Prism-Agents' session. Neither is built from the other.

**Consequences.** Deleting a conversation is two deletions, which the session's deletion performs together. The two can differ in form and never in substance, since both come from one event stream.

**Rejected.** *Render the transcript from the agent's session.* It is compacted, and holds what a user must not see. *Give the model Studio's transcript.* Studio would own context management, which is the agent runtime's.

## ADR-S13 — Studio is the operator's one console

**Context.** The suite's open decision SU-7: Prism AI Workflow, Prism-Agents and Prism Gateway each ship a console beside Prism-RAG's web client.

**Decision.** In the suite's host, Studio's operate area is the console: runs, the inbox, usage, audit and health, over the planes. The suite's host does not map the three consoles. Each stays with its component for use alone.

**Consequences.** An operator has one place. Studio's operate screens must keep up with what the components record, which the planes' contract suites watch.

**Rejected.** *Link to the three consoles.* Three sign-ins of the same person and three designs. *Embed them in frames.* The same, in one window.
