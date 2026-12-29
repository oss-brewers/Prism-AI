# 09 — Operations, Testing and Observability

How a builder tries a design, how an operator sees and runs the product, and how the product itself is tested.

## 1. Trying a design

### 1.1 Test runs

| Topic | Design |
|---|---|
| What runs | The draft, test-published ([document 04](04-compilation-and-publishing.md), section 8). The same components, the same node pack, the same policy as a live run |
| How it is marked | `run_links.mode = test`. The run's metadata carries `prism.studio.test = true`, which the components record with it. Usage is tagged, so that the ledger can leave tests out of an app's cost |
| Input | A message, a form for the `begin` node's fields, or a saved example |
| What the canvas shows | The run overlay: nodes turn as they start and finish, the path taken is drawn, a waiting node shows what it waits for |
| What a node shows | Its resolved input, its output, its duration, its tokens and cost, its retries, and for an agent node its steps: each model call, each tool call with arguments and result, each retrieved passage with its score, each guardrail verdict |
| Where that comes from | The run's events and records in the component that ran it, read through the agent and run planes. Studio stores a link and no copy |
| Answering | A question or an approval raised by a test run is answered in the test pane, by the builder, whatever the assignment says. That a builder decided their own test is recorded, and policy can forbid it |

### 1.2 One node alone

`POST …/draft/nodes/{node}:run` runs a single node with inputs given by hand, or taken from the same node in an earlier run. It is a flow plan of that one node behind a `begin`, test-published and run. A container runs with its body.

### 1.3 Dry runs

A dry run starts the run with the component's dry-run setting: Prism-Agents then replaces a tool that has an effect by its declared or recorded result. A flow's `http-request` and `code` nodes do the same through the node pack. The overlay marks each node that was not really executed.

### 1.4 Evaluation

| Topic | Design |
|---|---|
| A set | Cases, each an input and what is expected. The form is that of `PrismAI.Agents.Evaluation` (`EvaluationSet`: status, end reason, tools that must or must not be called, output, citations, limits on cost, steps and tokens), stored in Studio's tables and exportable as its JSON Lines |
| A run of a set | Against a version, or a draft. Each case is a test run. Results are kept case by case: passed or failed, why, cost, duration |
| Grading | Rules where a rule can decide: an exact value, a pattern, a tool that was called, a source that was cited. A model grader for the rest, through Prism Gateway with the use `studio.evaluation.grade`, with its verdict and its reason kept |
| Comparison | Two runs of one set side by side, case by case, with the differences in outcome, cost and duration |
| A gate | An app names sets. Its live version cannot be set to a version whose latest run of a named set failed or is missing |
| Retrieval | A context layer's retrieval is evaluated by Prism-RAG's own evaluation, on its own sets, through the forwarded routes. Studio's sets are for whole designs, and may assert citations |
| From a run to a case | "Save as a case" on any run makes a case from its input and, after the builder's correction, its expected result |

## 2. Operating

### 2.1 Runs

| Topic | Design |
|---|---|
| The list | From `run_links`, joined at read time with the state each component reports. Filters: app, design, version, who started it, state, mode, period, cost |
| One run | Its canvas with the overlay; its timeline of events; its model calls with their cost, from the model plane by the run tag; its approvals; its trace identifier, as a link to the telemetry backend where one is configured |
| Control | Cancel, suspend, resume, run again: calls to the component that runs it, with the person's permission |
| Why it failed | The failing node, the error's code and whether a retry can succeed, the component's own reason. A refusal by policy names the rule and where it is set |

### 2.2 The inbox

One list of what waits for a person, from three places.

| Item | From | Decided by |
|---|---|---|
| An approval of a tool call | The agent plane's approvals | `DecideAsync` there |
| An approval step of a flow | The run plane's approval queue | `DecideAsync` there |
| A question | Pending inputs of an agent run; requests of a workflow instance | An answer to the same |
| A pending change of a live version | Studio's own | A second person |

The inbox does not copy the items. It reads the three queues for the person's workspace and assignments, and merges them by time. Each item shows what is asked, the run and its app, the policy that asked, who else may decide, and when and how it expires. A notification is sent when an item is assigned: in Studio, and by email where the person allows it.

In the target, approvals of tool calls are in Prism AI Workflow's queue as well, and the first two rows are one.

### 2.3 Usage and cost

Read from Prism Gateway's ledger through the model plane, grouped by day, model, feature, user, session, run and agent. Studio adds two groupings of its own, by joining the run tag with `run_links`: by app, and by design and version. Tests are shown apart. A cost that the price table does not cover is shown as unknown, never as zero.

### 2.4 Audit

A search over the deployment's trail for the workspace: by actor, action, target, run and period. Export and verification are the audit store's own operations, started from Studio. An operator's view covers the system chain.

### 2.5 Health

| Check | Shows |
|---|---|
| Each plane | Reachable, the component's version, and whether that version is one this Studio supports |
| Provisioning | Workspaces whose settings a component has not taken |
| The scheduler | The age of the oldest due schedule |
| The artefact reader | For each runtime host, the last read and its outcome |
| Context bindings | Each binding's reachability and Prism-RAG's own readiness |

`/health/live` and `/health/ready` follow the suite contract. Readiness needs PostgreSQL and the three components that are mandatory for the host's roles. Prism-RAG is never required for readiness.

## 3. Hosting

| Topic | Design |
|---|---|
| One build, roles by configuration | `Prism:Studio:Host:Roles` ([document 01](01-solution-structure-and-conventions.md), section 7) |
| Composition | `Prism.Studio.Host` registers Prism Gateway once, then Prism AI Workflow, then Prism-Agents on it, then the runtime pack, then, when enabled, Prism-RAG; then Studio's modules and the planes for the chosen bindings. The components' own composition extensions are used and not repeated |
| Start-up | Options are validated. The schema version of each component is checked. The context plane's availability is decided once and logged. A missing mandatory component stops the host with the name of the setting |
| Shutdown | The host stops accepting work, lets open streams end with a final event that tells the client to reconnect elsewhere, and finishes or leaves checkpointed what is in flight, within 30 seconds |
| Scaling | Every role is stateless except for PostgreSQL. Schedules and other singletons are held by leases. Any instance of `apps` serves any stream, since sequences are the components' |
| Deployment assets | Compose files for Minimal and Standard and Kustomize manifests for Scale, built on the assets Prism-RAG has, with the roles of this product. They become the suite's one set of deployment assets (SU-3 of the simplification plan) |
| Upgrade | The suite's: migrations first, then the new version. A runtime pack reads the artefacts of the versions it supports, so that `runtime` and `design` can be upgraded one after the other |
| Backup | PostgreSQL and the blob store, at one point in time. Published artefacts are in PostgreSQL, so a restore brings back every version |

## 4. Observability

| Topic | Design |
|---|---|
| Names | Service `prism-studio`, namespace `prism`. Sources and meters `Prism.Studio.<Area>`. Attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id`, and `prism.studio.app`, `prism.studio.design`, `prism.studio.version` |
| One trace | A request to an app starts the trace. The run in the component is its child. When a run parks, its trace context is stored with it by the component, and the resumed work links back |
| Content | Absent from spans and logs by default. A workspace may turn it on where the deployment allows it |

| Instrument | Kind | Meaning |
|---|---|---|
| `prism.studio.app.requests` | Counter | Requests by app kind and outcome |
| `prism.studio.app.first_event.duration` | Histogram | From a request to the first event sent |
| `prism.studio.app.overhead.duration` | Histogram | Studio's own time before the component is called (STU-PERF-4) |
| `prism.studio.streams.open` | Gauge | Open event streams |
| `prism.studio.publications` | Counter | By kind and outcome |
| `prism.studio.publication.duration` | Histogram | — |
| `prism.studio.validation.findings` | Counter | By code |
| `prism.studio.artefact.reads` | Counter | By reader and cache hit |
| `prism.studio.inbox.waiting` | Gauge | Items waiting, by kind |
| `prism.studio.inbox.wait.duration` | Histogram | From an item's arrival to its decision |
| `prism.studio.scheduler.lag` | Gauge | Age of the oldest due schedule |
| `prism.studio.provisioning.pending` | Gauge | Projections not yet applied |
| `prism.studio.plane.calls` | Counter | By plane, operation and outcome |

A dashboard for these, a view for one workspace and a drill-down for one run ship with the deployment assets, beside the components' own.

## 5. Test strategy

### 5.1 Tiers

| Tier | What | With |
|---|---|---|
| Unit | Domain rules; the canvas library (serializer, references, validator, compilers) | Nothing external. The canvas library has no I/O, so all of it is unit-tested |
| Golden files | For each fixture canvas: its findings, its plan, its templates. A change of output is a reviewed change of a file | The fixtures of the moved code, and one for every node type and every team pattern |
| Component | A module with its store | PostgreSQL in a container; fakes of the planes from `PrismAI.Studio.Testing` |
| Runtime | A plan built into a definition and run | `PrismAI.Agents.Testing` (scripted model steps, fake tools) and `PrismAI.Gateway.Testing`; Prism AI Workflow with its in-memory stores |
| Contract | Each plane binding against the component it binds | The real component in process; and its HTTP form in a test host. The same suite runs on both bindings (STU-PLT-9) |
| End to end | The six solution templates, built through the API, published and run | The whole host in a container, with a scripted model |
| Client | Components and screens; the canvas's state; accessibility | Vitest, the testing library, a mock server generated from the OpenAPI description |
| Browser | The timed journeys STU-UX-1 and STU-UX-2; hostile content; the host's content policy; passkey registration and sign-in with a real authenticator | A browser driver against the end-to-end host; Chromium's virtual authenticator for the passkey ceremonies |

### 5.2 Tests that hold the architecture

| Test | Holds |
|---|---|
| `StudioRunsNothingTests` | STU-PLT-1: no type of Studio implements a chat client, a run loop, a search or a sandbox; no project references a provider's package |
| `ReferenceRuleTests` | The ten rules of [document 01](01-solution-structure-and-conventions.md), section 3 |
| `WithoutContextTests` | STU-PLT-4: the whole suite runs with the context plane absent, and the three context packages are not loaded |
| `RuntimeAloneTests` | A host with the runtime pack and no module serves a published agent and a published flow |
| `AppsAloneTests` | STU-PUB-13: the apps part serves a chat with the design part stopped |
| `DeterministicCompilerTests` | The same document and references give byte-identical artefacts |
| `TwoBuildsEqualTests` | Two builds of one agent plan give definitions that Prism-Agents hashes alike |
| `OldPlanTests` | A plan written by each supported earlier version still builds and runs |
| `ValidatorParityTests` | The client's rules and the server's give the same findings on the golden documents |
| `WebUsesPublicApiTests` | The client requests no path outside the description |

### 5.3 Security and isolation

| Suite | Checks |
|---|---|
| The suite's isolation suite | Run against `prism_studio`: a second workspace reads and writes nothing of the first, in every table and through every route |
| `PlaneIdentityTests` | Every plane call carries the tenant and the principal of the request, and never more permissions than the person has |
| `SecretLeakTests` | A marker secret appears in no response, log, trace, event, artefact or export |
| `HostileContentTests` | A corpus of markup, script and instruction strings is rendered inert by the client and is followed by no prompt Studio assembles |
| `WebhookSecurityTests`, `EmbedTokenTests` | STU-SEC-4 and STU-SEC-5 |

### 5.4 Gates

A change merges when formatting and analysis pass with warnings as errors, the unit, golden, component, runtime and client tiers pass, coverage holds at the thresholds of the moved code, the architecture tests pass, and the OpenAPI description shows no breaking difference. The contract and end-to-end tiers run on every push to the main branch and before a release. Coverage is the merge of the tiers' reports of the current code: a report counts only while every source of the assemblies it measured is as it was compiled, which the checksums in their symbol files tell, so a tier the change did not reach keeps its report and a run over binaries older than the source counts for nothing ([implementation document 00](../implementation/00-solution-structure-and-bootstrap.md), section 4).
