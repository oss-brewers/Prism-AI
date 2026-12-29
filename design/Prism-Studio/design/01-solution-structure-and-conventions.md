# 01 — Solution Structure and Conventions

Which projects make up Prism AI Studio, what each may reference, and the rules its code follows.

## 1. Layout

The product lives in `products/Prism-Studio`, a folder of the suite's repository. Its documents live in `design/Prism-Studio`.

```
products/Prism-Studio/
  Prism.Studio.slnx
  Directory.Build.props, Directory.Packages.props, global.json
  src/
    Abstractions/     Prism.Studio.Abstractions
    Canvas/           Prism.Studio.Canvas
    Modules/          Identity, Workspaces, Design, Catalogue, Publishing, Apps, Channels, Operate
    Runtime/          Prism.Studio.Runtime, Prism.Studio.Nodes, Prism.Studio.Nodes.Context
    Planes/           Prism.Studio.Planes.InProcess, .Http, .Context
    Stores/           Prism.Studio.Stores.PostgreSql
    Plugins/          Channels.Slack, .Teams, .Telegram, .Discord, .WhatsApp; Tools.*
    Server/           Prism.Studio.Server
    Web/              prism-studio-web
    Clients/          Prism.Studio.Client, prism-studio-client-ts
    Testing/          Prism.Studio.Testing, Prism.Studio.Extensions.Testing
  hosts/              Prism.Studio.Host, Prism.Studio.Migrator, Prism.Studio.Cli
  tests/
  build/, deploy/, docs/
```

Namespaces are `Prism.Studio.*` and packages `PrismAI.Studio.*`, as in Prism-Agents and Prism Gateway. Code that arrives from Prism-RAG is renamed from `PrismRag.*` when it is moved, in the commit after the move, so that the move itself is a pure rename in the history.

## 2. Projects

| Project | Package | Content | Origin |
|---|---|---|---|
| `Prism.Studio.Kernel` | in `PrismAI.Studio` | Results, errors, identifiers, the base types of the domain | Forked from `PrismRag.SharedKernel` at Prism-RAG's fixed point. Prism-RAG keeps its own |
| `Prism.Studio.Infrastructure` | in `PrismAI.Studio` | Persistence conventions, the tenancy interceptor, dispatching, the outbox and inbox, jobs and leases, API conventions, idempotency, hosting roles, localisation, redaction, telemetry | Forked from the parts of `PrismRag.Infrastructure` that the moved modules use. Prism-RAG keeps its own |
| `Prism.Studio.Abstractions` | `PrismAI.Studio.Abstractions` | The canvas document types, the canonical form (`Canonical`), the artefact contracts (`AgentPlan`, `FlowPlan`, `ContextPlan`) with their schemas' validator (`PlanSchema`), the plane interfaces and `NullContextPlane`, the extension points (`IWorkflowNodeFactory`, `IChatChannel`, `IToolSource`, `IGuardrailFactory`) | Moved in part: the node and channel ports of `PrismRag.Abstractions` and `PrismRag.Abstractions.Agents` |
| `Prism.Studio.Canvas` | `PrismAI.Studio.Canvas` | The serializer, the node catalogue model, references, the expression language, the validator, the four compilers. No I/O and no component reference | Moved: `PrismRag.AI/Canvas`, without its executors |
| `Prism.Studio.Identity` + `.Contracts` | in `PrismAI.Studio` | Accounts, sign-in, second factors, passkeys, external login, provisioning, keys, embed tokens | Moved: module Identity, without workspaces |
| `Prism.Studio.Workspaces` + `.Contracts` | in `PrismAI.Studio` | Workspaces, members, invitations, roles, grants, policy, provisioning of tenants in the components, offboarding | Moved from Identity and Platform; the provisioning is new |
| `Prism.Studio.Design` + `.Contracts` | in `PrismAI.Studio` | Solutions, designs, drafts, versions, releases, the gallery, import and export | Adapted: the authoring parts of module Agents |
| `Prism.Studio.Catalogue` + `.Contracts` | in `PrismAI.Studio` | Tool registrations and credentials, MCP servers, skills, prompts, guardrail choices, sandbox profiles; the merged node catalogue | Adapted: tool and MCP parts of module Agents; sandbox administration of Platform. Skills are new |
| `Prism.Studio.Publishing` + `.Contracts` | in `PrismAI.Studio` | Validation against policy, reference resolution, the publication transaction, the artefact store's write side | New, around the moved publish logic |
| `Prism.Studio.Apps` + `.Contracts` | `PrismAI.Studio.Apps` | Apps, sessions, transcripts, feedback, attachments, schedules, webhooks, the OpenAI-form endpoint | Adapted: module Conversations, and sessions, webhooks and schedules of module Agents |
| `Prism.Studio.Channels` + `.Contracts` | in `PrismAI.Studio.Apps` | Channel configuration, platform sessions | Moved: module Channels |
| `Prism.Studio.Operate` + `.Contracts` | in `PrismAI.Studio` | The run list, the inbox, usage views, audit views, health, evaluation sets, retention, outbound webhooks | Adapted: parts of module Platform; the rest is new, over the planes |
| `Prism.Studio.Runtime` | `PrismAI.Studio.Runtime` | `StudioAgentSource`, `StudioWorkflowSource`, the artefact reader, tool, guardrail and skill resolvers | New, around the moved canvas compiler's back end |
| `Prism.Studio.Nodes` | `PrismAI.Studio.Nodes` | The node executors | Moved: `PrismRag.Plugins.Nodes`, `NodeExecutor` and its helpers |
| `Prism.Studio.Nodes.Context` | `PrismAI.Studio.Nodes.Context` | Retrieval, answer, memory read and write | Moved: the retrieval and memory nodes |
| `Prism.Studio.Planes.InProcess` | `PrismAI.Studio.Planes.InProcess` | Bindings of the model, agent and run planes to the components' services | New |
| `Prism.Studio.Planes.Http` | `PrismAI.Studio.Planes.Http` | Bindings of the same planes to the components' routes | New |
| `Prism.Studio.Planes.Context` | `PrismAI.Studio.Planes.Context` | The context plane | New |
| `Prism.Studio.Stores.PostgreSql` | `PrismAI.Studio.Stores.PostgreSql` | Contexts, migrations, row-level security, the artefact store | Adapted from the moved modules' stores |
| `Prism.Studio.Server` | `PrismAI.Studio.Server` | Route groups, the event streams, problem mapping | New, on the API conventions of `Prism.Studio.Infrastructure` |
| `Prism.Studio.Testing` | `PrismAI.Studio.Testing` | Fakes of the planes for the modules' and plugins' tests, which pass the planes' contract suite, and the fixture canvases and plans; a test project of its own | New |
| `prism-studio-web` | `PrismAI.Studio.WebUI` | The web client | Moved: `prismrag-web` |
| `Prism.Studio.Host` | image `prism-studio` | The role-selectable host | Adapted: `PrismRag.Api` and `PrismRag.Worker` |
| `Prism.Studio.Cli` | `PrismAI.Studio.Cli` | The tool `prism-studio` | Moved in part: the non-knowledge commands of `PrismRag.Cli` |

## 3. Reference rules

Held by architecture tests, as Prism-RAG's are.

| # | Rule |
|---|---|
| 1 | A module references another module only through its `Contracts` project |
| 2 | `Abstractions` references `Microsoft.Extensions.AI.Abstractions`, the `Microsoft.Extensions` abstraction packages and nothing of the suite |
| 3 | `Canvas` references `Abstractions` only. It does no I/O: no database, no HTTP, no clock but one it is given |
| 4 | No module references a component's package. A module reaches a component through a plane interface of `Abstractions` |
| 5 | Only `Runtime`, `Nodes` and `Planes.InProcess` reference `PrismAI.Agents*`, `PrismAI.Workflow*` and `PrismAI.Gateway*` |
| 6 | Only `Nodes.Context` and `Planes.Context` reference `PrismAI.RAG.*`. Only the host references those two, besides their own tests and the documents' tests (`Prism.Studio.Docs.Tests`), which read the context plane's options to document them and run nothing of it |
| 7 | No project of Studio defines a type that implements `IChatClient`, constructs a provider's client, calls a search index, or implements a workflow or agent run loop. This is requirement STU-PLT-1 |
| 8 | `Runtime` does not reference a module. It reads artefacts through `IPublishedArtifactReader`, and keeps two small tables of its own, the effect ledger and the timers of the `delay` node |
| 9 | Domain types reference neither Entity Framework, ASP.NET Core nor a component |
| 10 | The web client calls only the public API. A test fails on a request to any other path |
| 11 | Only tests reference `Prism.Studio.Testing`, and it references `Abstractions` alone, so that a module's tests never depend on a component through its fakes |

Rule 2 is why the canonical form and the plans' schema validator are in `Abstractions`: the runtime, which references no canvas, versions and reads plans with them, and `PlanSchema` interprets the JSON Schema keywords the embedded schemas use rather than take a validation package. `NullContextPlane` is there too, so that a host without any context package can register it.

![Project references. Dotted arrows leave the product](images/project-references.svg)

*Figure 1. Project references. Dotted arrows leave the product.*

## 4. Why the runtime pack is apart

`Runtime` and `Nodes` are loaded by the process that runs agents and workflows. In the Minimal profile that is Studio's own host. In the Scale profile it is a host that has no design part at all. So the pack has three constraints that the modules do not have:

- It references no module, so that it can be installed alone.
- It reads one thing from Studio, published artefacts, through one interface with two implementations: PostgreSQL, and HTTP with a cache.
- It is compatible across Studio versions: a pack of version *n* builds a definition from an artefact written by any version from the oldest it supports to *n* ([document 04](04-compilation-and-publishing.md), section 7).

## 5. Module shape

Each module is two projects, as in the code that is moved.

| Project | Visibility | Holds |
|---|---|---|
| `Prism.Studio.<Module>` | Internal | `Domain` (aggregates, rules), `Application` (commands, queries, handlers), `Infrastructure` (stores, mappers), `Endpoints` (route groups) |
| `Prism.Studio.<Module>.Contracts` | Public | Commands, queries, data contracts, events, the module's interfaces for other modules |

Cross-module effects travel as integration events through the outbox, unless a synchronous answer is needed.

## 6. Conventions

| Topic | Convention |
|---|---|
| Results | A handler returns `Result<T>` with a typed `Error`. Exceptions are for defects. A port that fails for a reason that may pass throws a transient exception that says so |
| Errors over HTTP | Problem details with a stable code (`studio.<area>.<reason>`), field errors, a trace identifier and `retryable`. The title is the code's own, in the caller's language, from the problem texts of section 8; a code without texts has its kind's. A component's code passes through unchanged (`model.*`, `quota.*`, `gateway.*`, an agent's, a workflow's) |
| Identifiers | Time-ordered, opaque. A name that a person gives has a slug beside it: lower-case letters, digits and single hyphens, starting with a letter. The slug is what the components see, and it never changes. [Document 02](02-domain-and-data-design.md), section 3.2, gives the lengths |
| Time | UTC, RFC 3339. A clock is injected |
| Tenancy | The workspace is ambient. No repository method takes it from its caller. It is enforced by a query filter and again by row-level security |
| Configuration | Under `Prism:Studio:`, bound to validated options. A start-up error names the setting and the fix |
| Telemetry | Activity sources and meters named `Prism.Studio.<Area>`; metrics `prism.studio.<area>.<name>`; the attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id` |
| Content in telemetry | None by default |
| Analyzers | All rules, warnings as errors. A suppression is in `.editorconfig` with its reason |
| Tests | Written first. Deterministic: the components' own testing packages stand in for models and runs (`PrismAI.Gateway.Testing`, `PrismAI.Agents.Testing`) |
| Client | TypeScript in strict mode. Types of the API are generated from the OpenAPI description. No hand-written request types |

## 7. Configuration root

| Key | Meaning |
|---|---|
| `Prism:Studio:Host:Roles` | `design`, `apps`, `runtime`, `context`, `scheduler`, `channels`, or `all` |
| `Prism:Studio:Tenancy:Mode` | `multi`, or `single` with a named workspace and no sign-in (STU-WSP-9) |
| `Prism:Studio:Identity:*` | Local accounts, external providers, sessions, second factors, provisioning |
| `Prism:Studio:Planes:<Plane>:Binding` | `inprocess` or `http`; for `http`, the address and the audience |
| `Prism:Studio:Planes:Context:Enabled` | Off by default. On, with a binding, when a deployment has Prism-RAG |
| `Prism:Studio:Artefacts:Reader` | `postgresql` or `http`, for a runtime host |
| `Prism:Studio:Policy:*` | The deployment's ceilings: models, tool risk, MCP hosts, sandbox isolation, limits |
| `Prism:Studio:Apps:*` | Stream limits, attachment limits, session retention |
| `Prism:Studio:Stores:PostgreSql:*` | The connection |

The components keep their own roots (`Prism:Gateway:`, `Prism:Agents:`, `Prism:Workflow:`, `Prism:Rag:`). Studio's host binds them and does not copy them.

## 8. Documents

The product's documents are in `products/Prism-Studio/docs`, beside its code, so that a change and its documentation travel in one commit.

| Document | For | Holds |
|---|---|---|
| `builders/` | People who make solutions | A first agent, a team, a flow, a context layer, trying and evaluating, publishing and apps, a delivery pipeline; the gallery's six templates are its worked examples |
| `administrators/` | Workspace administrators | Members and roles, groups and grants, policy, the catalogue, keys and embed tokens, quotas, retention, privacy and the audit trail |
| `operators/` | Those who run a deployment | The three profiles, roles and planes, configuration, health, telemetry and the dashboards, upgrade, backup, the deployment's policy |
| `extensions/` | Extension authors | Node types, tool sources, guardrails, channels and templates, the conformance kit and the sample extension |
| `reference/` | Everyone | The API, events of a run, error codes, validation codes, node types, plan schemas, configuration and telemetry |
| `interim-measures.md`, `changes-from-moved-code.md`, `migrating-from-prism-rag.md` | Operators and Prism-RAG's pre-release users | The interim measures and the condition that ends each (from STATUS, section 4); every behaviour of the moved code that changed, with its reason; what moved from Prism-RAG's pre-release and what to do |

**The reference is written from the product.** Each page but one is generated by the documents' tests: the API from `openapi/v1.json`, error codes from the problem texts and `StudioErrors`, validation codes with their message and fix from `RuleCatalogue`, node types from the catalogue's descriptors, plan schemas from the embedded schemas, configuration from the options classes and their XML documentation, telemetry from `deploy/telemetry.json`. Events of a run are written by hand from L09, section 4. Keys that the host reads by hand rather than through an options class, and the host's own keys, which carry no XML documentation, are documented in the operators' guide, not generated.

**Checked in the build.** `./build.ps1 docs` runs `Prism.Studio.Docs.Tests`, and `./build.ps1 docs -Fix` writes the generated parts again; the same tests run in `test-unit`, so a stale document fails the pipeline. They fail when a generated part differs from the product, when a link does not resolve, when an option, error code, validation code, node type or instrument exists and is not documented or is documented and does not exist, and when a code sample is not part of a compiled source, does not parse, names a route the API does not have or a command the command line does not accept. Samples are checked statically in this way; the builders' delivery pipeline alone is run against the end-to-end host (`DocsSamplesTests`).

**Problem texts.** Every problem code has a title that says what happened, the pattern of its detail and the next step, in `Localization/problems.{language}.json` of `Prism.Studio.Infrastructure`, read through `ProblemTexts`. A problem's title is its code's (section 6), and the error reference is written from the English file. The web client keeps its own sentence and next step for each code (`lib/problemMessages.ts`). `ErrorMessageReviewTests` fails on a code the product can answer with that lacks a title, a detail or a next step in any language, on words for a code that does not exist, on a code the web client cannot word, and on a validation rule without a message and a fix.

## 9. Versions pinned

| | Version | Rule |
|---|---|---|
| .NET | 11 | The suite's |
| Microsoft Agent Framework | The suite release's one version | Referenced by `Runtime` and `Nodes` only, through the components' packages |
| `Microsoft.Extensions.AI` | The version Prism Gateway needs | — |
| React, TypeScript, Vite, Fluent UI, `@xyflow/react` | Those of the moved client | Raised in a work package of their own, never with a feature |

Exact numbers are kept in `Directory.Packages.props` and the client's `package.json`, and listed in the bootstrap work package when it is written.
