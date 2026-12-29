# 08 — API and Web Client

The HTTP interface of Studio and the structure of its client. The client uses only this API.

**Owner's decision, 2026-12-25.** The client is Studio's own, written to [document 12](12-user-interface.md) and [L10](../low-level-design/L10-web-client.md); it is not Prism-RAG's moved. Section 3 below is the earlier sketch of its structure, kept for its routes and navigation; where it and document 12 differ, document 12 holds.

## 1. API conventions

Those of the moved code (`PrismRag.Infrastructure/Api`), which become Studio's.

| Topic | Convention |
|---|---|
| Base | `/api/v1`. A workspace is in the path: `/api/v1/workspaces/{workspace}/…`. The tables below leave that prefix out |
| Description | OpenAPI 3.1, generated from the routes, published at a stable address and with each release. A pipeline check fails on a breaking difference from the last release |
| Reference | *Proposed 2026-12-26 ([API surface report](../../design-changes/prism-suite-api-surface.md), section 9.3; AS-3).* A [Scalar](https://github.com/scalar/scalar) reference at `/scalar` (`Scalar.AspNetCore`), which lists one document for each installed component: Studio's, and those of Prism-Agents, Prism AI Workflow and Prism Gateway, generated in process by their own packages. Prism-RAG's is added when the deployment has a context layer, fetched through a route of Studio's when Prism-RAG is at an address. Each document's `servers` names where its routes are reached. It is on in development and off elsewhere (`Prism:Studio:Api:Reference:Enabled`) |
| Errors | RFC 9457 problem details: a stable `code`, field errors, a trace identifier, `retryable` |
| Collections | Cursor pagination, filters, sorting |
| Writes | An `Idempotency-Key` on a create. `If-Match` with an entity tag on an update. A draft uses its document hash for the same purpose |
| Long work | `202` with an operation resource that reports state, progress and result |
| Streams | Server-sent events with typed events, a sequence as the id, and resumption by `Last-Event-ID` |
| Authentication | A cookie session for the client, behind a back end for the front end, with a token against request forgery on every write. A bearer key for code |
| Versioning | A route that is deprecated answers with a `Deprecation` header and keeps working for at least 12 months |

## 2. Routes

### 2.1 Identity and workspaces

| Route | Purpose |
|---|---|
| `/auth/*`, `/me`, `/me/*` | Sign-in (password, passkey, identity providers, the second factor), the current user, their profile, second factors, passkeys and sessions. Outside a workspace |
| `GET, POST /workspaces`; `GET, PATCH, DELETE /workspaces/{workspace}` | Workspaces. A delete is an operation |
| `/members`, `/invitations`, `/groups`, `/grants`, `/api-keys` | Who is in a workspace and what they may do |
| `GET, PUT /policy`, `/policy/history`; `POST /policy:preview`; `GET, PUT /retention` | The workspace's policy. The preview lists the live versions a change would affect. How long runs, sessions and transcripts are kept |
| `GET /provisioning`; `POST /provisioning:retry` | Whether each component took the workspace's settings; try a failed step again now |
| `/scim/v2/*` | Provisioning, with its own tokens |

### 2.2 Design

| Route | Purpose |
|---|---|
| `GET, POST /solutions`; `GET, PATCH, DELETE /solutions/{solution}` | Solutions |
| `POST /solutions:from-template`; `GET /gallery` | The gallery |
| `POST /solutions/{solution}:export`; `POST /solutions:import` | Packages |
| `GET, POST /solutions/{solution}/designs`; `GET, PATCH, DELETE …/designs/{design}` | Designs |
| `GET, PUT …/designs/{design}/draft` | The draft. `PUT` carries the hash it started from |
| `POST …/draft:validate` | The checklist |
| `POST …/draft:sample` | For a context layer: its draft over one document, each stage's result (the sample pane) |
| `POST …/draft:lock`, `:unlock`; `GET …/draft/history` | The advisory lock; earlier saves |
| `POST …/designs/{design}:publish` | Publishes. Answers with the version, or the findings |
| `GET …/designs/{design}/versions`; `GET …/versions/{n}`; `POST …/versions/{n}:restore` | Versions |
| `GET …/versions/{n}/diff?against=` | A structural difference between two documents, by node |
| `POST /solutions/{solution}/releases` | Publishes several designs together |
| `POST …/designs/{design}:activate` | For a context layer: makes a version's templates current |

### 2.3 Catalogue

| Route | Purpose |
|---|---|
| `GET /catalog/nodes?kind=` | The palette |
| `GET /catalog/capabilities` | What the deployment and the workspace have: `context`, `sandbox`, each context binding |
| `/models/*` | A view over the model plane: `settings`, `connections/{name}:check`, `catalogue`, `routes`, `defaults`, `quotas` |
| `POST /playground/completions` | The playground, streamed |
| `/tools`, `/tools:from-openapi`, `/tools/{tool}:test`; `/tool-credentials` | Tools |
| `/mcp-servers`, `/mcp-servers/{server}:refresh`, `:accept-tools` | MCP servers |
| `/skills`, `/skills:import`, `/skills/{skill}/versions`, `…/files/{path}` | Skills |
| `/prompts`, `/guardrails`, `/sandbox-profiles`, `/sandbox-profiles/{profile}:probe`, `:run` | Prompts, guardrails, sandboxes |
| `/secrets` (names only), `PUT /secrets/{name}` | Secrets |
| `/context-bindings`, `/context-bindings/{binding}:check` | Connections to Prism-RAG |
| `/context/{binding}/{**path}` | Prism-RAG's own API, forwarded ([document 05](05-runtime-integration.md), section 3.4) |

### 2.4 Apps and runs

| Route | Purpose |
|---|---|
| `GET, POST /apps`; `GET, PATCH, DELETE /apps/{app}`; `PUT /apps/{app}/live`; `GET /apps/{app}/live/history` | Apps and their live versions |
| `/apps/{app}/sessions`, `…/sessions/{session}/messages`, `:cancel`, `/inputs/{requestId}`, `/feedback`, `/apps/{app}/attachments` | Chat |
| `POST /apps/{app}/runs`; `GET /runs`, `/runs/{run}`, `/runs/{run}/events`, `/runs/{run}/trace`; `POST /runs/{run}/cancel`, `/suspend`, `/resume`, `/rerun` | Runs |
| `POST …/designs/{design}/draft:run`; `POST …/draft/nodes/{node}:run` | A test run of a draft; one node alone |
| `GET /inbox`, `/inbox/events`; `POST /inbox/{item}/decision`, `/answer` | Everything that waits for a person |
| `/apps/{app}/schedules`, `/apps/{app}/webhook`, `/channels` | Triggers and channels |
| `/hooks/apps/{token}`, `/hooks/channels/{channel}` | Inbound calls. Outside the workspace prefix and the session |
| `/public/apps/{token}/*` | The embedded chat and search pages' interface |
| `/openai/v1/*` | The OpenAI form. Outside `/api/v1` |

### 2.5 Operate

| Route | Purpose |
|---|---|
| `GET /usage`, `/usage/sums` | From the model plane |
| `GET /audit`, `POST /audit:export`, `POST /audit:verify`, `GET /exports/{id}.jsonl` | From the agent plane: a search by actor, action, target, run and period; verification; an export run by the audit store, followed as an operation to its file, kept for a day |
| `/evaluation-sets`, `…/runs`, `…/comparison` | Evaluation |
| `GET /system/health`, `/system/components`; `GET /operations/{id}` | Each component's reachability and version. An operation's state (an export, a deletion) |
| `/admin/workspaces`, `/admin/workspaces/{workspace}`, `:suspend`, `:resume`, `/admin/policy`, `/admin/usage` | The operator's, outside a workspace |
| `/webhook-subscriptions` | Outbound webhooks |
| `GET /runtime/artefacts/{workspace}/{kind}/{name}/{version}`, `/runtime/blobs/{workspace}/{hash}` | For a runtime host that reads artefacts over HTTP. A service credential, and nothing else may call it |

## 3. The web client

### 3.1 Structure

```
prism-studio-web/src
  api/          generated types, the client, hooks (one file per area)
  app/          shell, router, providers, theme
  canvas/       the editor: one for four kinds
  components/   shared: schema form, model picker, reference picker, citation chip, source viewer, streaming text
  features/
    home/  solutions/  agents/  teams/  flows/  context/
    catalogue/ (models, tools, mcp, skills, guardrails, sandboxes, secrets)
    apps/  chat/  search/  inbox/  runs/
    operate/ (usage, audit, health, evaluation)
    settings/ (members, keys, policy)  admin/  auth/  public/
  i18n/  lib/  test/
```

| Area of the moved client | Becomes |
|---|---|
| `canvas/` | `canvas/`, extended for four kinds |
| `features/agents` | `features/flows`, `features/agents`, `features/teams`, `features/runs` |
| `features/chat`, `features/public`, `features/search`, `features/channels` | `features/chat`, `features/public`, `features/search`, and the channel screens of `features/apps` |
| `features/datasets`, `features/files`, `features/data-sources`, `features/pipelines` | `features/context`, over the forwarded routes |
| `features/settings`, `features/admin`, `features/auth` | `features/catalogue`, `features/settings`, `features/operate`, `features/admin`, `features/auth` |

### 3.2 Navigation

| Area | Screens | Shown when |
|---|---|---|
| Home | Solutions, recent work, what waits for me, the gallery | Always |
| Build | A solution: its agents, teams, flows, context layers, apps; the canvas of each | Builder and above |
| Context | Datasets, files, sources, templates, retrieval tests, artifacts and the graph, memories | The capability `context` |
| Catalogue | Models and the playground, tools, MCP servers, skills, guardrails, sandboxes, secrets | Builder to read, administrator to change |
| Apps | The apps I may use; a chat | Always |
| Operate | Runs, the inbox, usage, audit, evaluation, health | By permission |
| Settings | Members, groups, keys, policy, retention | Administrator |
| Admin | Workspaces, the deployment's policy, cross-workspace usage | Operator |

### 3.3 The canvas editor

One editor for the four kinds, as the moved editor is one for two.

| Part | Design | Origin |
|---|---|---|
| `FlowCanvas` | React Flow. Two visual node types, a step and a container, whatever the node's catalogue type. A kind supplies a layout rule: a star for an agent, lanes for a context layer, a free graph for a flow | Moved |
| `canvasStore` | A Zustand store of the document, the selection, the undo stack and the findings. Every edit is a command that can be undone | Moved |
| `catalogue.ts` | Derives ports, defaults and single-use rules from the catalogue items. Holds no node kind by name, except the layout hints of a kind | Moved; its special cases for pipeline nodes become catalogue data |
| `NodePalette` | Grouped by category, searched, filtered by kind and capability. A disabled item says what is missing | Moved |
| `NodeConfigPanel` | A form generated from the node's schema, with the editors the annotations name | Moved |
| `VariablePicker` | Offers references in scope and of a fitting type | Moved |
| `ChecklistPanel` | The findings, each of which selects its node | Moved |
| `VersionsPanel` | Versions, differences, restore | Moved |
| `useDraftSync` | Saves against the document hash, keeps unsent edits locally, and resolves a conflict | Moved |
| `RunOverlay` | Draws a run on the canvas: the path taken, the node in progress, each node's input, output, time and cost | Moved from the agent run screen |
| Keyboard and screen reader | Every operation has a key. A node's connections are also a list, so that a graph can be built without a pointer | Moved, extended |
| Large canvases | Only what is in view is rendered. Layout runs in a worker | New |

### 3.4 Kind-specific surfaces

| Kind | Beyond the generic editor |
|---|---|
| Agent | The centre node opens the instructions in a wide editor with variables and a "try it" pane beside it: a chat with the draft |
| Team | The pattern is chosen first and decides what a connection means. Limits of the tree are shown as one budget that members draw on |
| Flow | The run overlay; single-node runs; the error branch of each node |
| Context | A sample document is pinned to the ingestion lane, and each stage shows its result for it: blocks, chunks, extracted fields. A question is pinned to the retrieval lane, and the strategy shows its trace |

### 3.5 State and data

| Topic | Design |
|---|---|
| Server state | TanStack Query, with hooks generated per route group. Keys carry the workspace |
| Client state | Zustand for the canvas and for a conversation in progress; nothing else is global |
| Streams | One reader for server-sent events, with reconnection by the last event id, used by chat, runs and ingestion progress |
| Types | Generated from Studio's OpenAPI description, and from Prism-RAG's for the forwarded routes. A build fails when a description and the client disagree |
| Capabilities | Read once for a workspace from `/catalog/capabilities`. Routes, navigation items and palette entries that need a missing capability are not rendered |

### 3.6 Security in the client

| Rule | How |
|---|---|
| No token in the browser | The cookie session of the back end for the front end |
| Content is inert | Text as text. Markdown through a sanitiser with an allow-list of elements and no raw HTML. Code is highlighted, never run. A test renders a corpus of hostile strings |
| Policy | A content security policy without inline script; frames only for the embed page's own origin list |
| Embedding | The embedded page is a separate entry with its own bundle and no access to the workspace's session |
| Secrets | A secret field is write-only. The client's state never holds a value after the request |

### 3.7 Theming, languages, accessibility

The moved client's: Fluent UI tokens with light, dark and high-contrast themes; i18next with a completeness test over every locale; a test of each screen with an accessibility checker; right-to-left layout by logical properties.

## 4. Clients for code

| Client | From | Covers |
|---|---|---|
| `PrismAI.Studio.Client` (.NET) | The OpenAPI description | Apps, runs, sessions, solutions, publication |
| `@prism-studio/client` (TypeScript) | The same | The same; used by the web client itself |
| `prism-studio` (command line) | The .NET client | Sign-in, workspaces, solutions (export, import, validate, publish), apps (list, set live), runs (start, follow), evaluation (run, compare) |
