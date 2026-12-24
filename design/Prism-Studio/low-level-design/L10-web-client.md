# L10 — Web Client

The structure and behaviour of `prism-studio-web`: the canvas store and its commands, how a draft is kept in step with the server, how the catalogue drives what is drawn, the stream reader, and the run overlay. The client is Prism-RAG's `prismrag-web`, moved; file and symbol names are its own.

## 1. Stack and structure

| Concern | Library | Use |
|---|---|---|
| View | React 19, TypeScript in strict mode | Function components only |
| Build | Vite; Vitest for tests | One entry for the application, one for the embedded pages |
| Components | Fluent UI 9 | Tokens for light, dark and high-contrast themes |
| Canvas | `@xyflow/react` 13; `@dagrejs/dagre` for layout | Two visual node types |
| Server state | TanStack Query 5 | One hook file for each route group |
| Client state | Zustand 5 | A store for each open canvas, and one for each conversation in progress |
| Routing | React Router 8 | Routes are lazy, by area |
| Forms | `@rjsf/core` with Studio's own widgets | A node's panel, from its schema |
| Text | i18next; react-markdown with a sanitising schema; Shiki for code | — |
| Documents | pdf.js | The source viewer |

```
src/
  api/            client.ts (fetch, problem parsing, the forgery token), generated/ (OpenAPI types of Studio and of Prism-RAG), hooks per area, sse.ts
  app/            App, AppShell, router, providers, theme, capabilities
  canvas/         document.ts, catalogue.ts, canvasStore.ts, commands/, FlowCanvas, NodeCard, NodePalette, NodeConfigPanel,
                  VariablePicker, ChecklistPanel, VersionsPanel, RunOverlay, layout/ (per kind), validation/ (passes 1 to 4), useDraftSync.ts
  components/     SchemaForm and its widgets, ModelPicker, ReferenceInput, RuleBuilder, TemplateEditor, CitationChip, SourceViewer, StreamingText, …
  features/       one folder for each area of design 08
  lib/            runState.ts, webauthn.ts, format.ts
```

A feature imports from `api`, `components`, `canvas` and `lib`, and never from another feature. An ESLint rule holds it.

## 2. The canvas document in the client

*Moved*: `canvas/document.ts`.

```ts
export type CanvasKind = 'agent' | 'team' | 'flow' | 'context';          // was 'agent' | 'pipeline'

export interface CanvasNodeDocument { id: string; type: string; name?: string; config?: Record<string, unknown>; body?: CanvasGraphDocument; }
export interface CanvasEdgeDocument { from: string; to: string; port?: string; }
export interface CanvasGraphDocument { nodes: CanvasNodeDocument[]; edges: CanvasEdgeDocument[]; }
export interface CanvasDocument extends CanvasGraphDocument {
  schemaVersion: string; kind: CanvasKind; settings?: Record<string, unknown>;
  variables?: CanvasVariables; layout?: Record<string, LayoutEntry>;
  [extra: string]: unknown;                                               // unknown properties are kept and written back
}

export type StepNode = Node<StepData, 'step' | 'container'>;              // the two visual types
export type LinkEdge = Edge<LinkData>;
export const defaultPort = 'default', errorPort = 'error', defaultInput = 'in';
export const reservedIds = new Set(['sys', 'conv', 'env', 'loop', 'item']);
```

The store does not hold the document. It holds React Flow's nodes and edges and derives the document on demand, with `document()`, so that there is one source for what is drawn. `canvasSerializer.ts` converts both ways and is tested with round-trip fixtures: a document read and written back is equal in canonical form, unknown properties included.

## 3. The store

*Moved*: `canvas/canvasStore.ts`. One store for each open canvas, created by `createCanvasStore(content, catalogue)` and provided by context.

```ts
export interface CanvasState extends CanvasContent {
  // content: kind, schemaVersion, settings, variables, extra, nodes: StepNode[], edges: LinkEdge[]
  catalogue: ReadonlyMap<string, NodeType>;
  selection: ReadonlySet<string>; focused: string | null; configOpen: string | null; connecting: ConnectionDraft | null;
  past: Patch[]; future: Patch[];                       // undo and redo
  revision: number; savedRevision: number; dirty: boolean;
  issues: readonly ChecklistItem[]; serverIssues: { forHash: string; items: readonly ChecklistItem[] } | null;
  runStates: Readonly<Record<string, NodeRunState>>;    // the overlay
  announcement: Announcement | null;                    // for a screen reader

  load, setCatalogue, onNodesChange, onEdgesChange, connect, addNode, removeNodes, removeEdges, deleteSelection,
  duplicate, copy, paste, updateConfig, rename, moveBy, setPositions, focus, startConnecting, completeConnecting,
  cancelConnecting, openConfig, undo, redo, markSaved, markDirty, setIssues, setRunStates, announce, document,
  updateSettings, updateVariables;                      // new in Studio
}
```

### 3.1 Commands and undo

Every change of the document is a command that produces a `Patch`: the inverse and forward changes of nodes, edges, settings and variables.

| Rule | Detail |
|---|---|
| What is undoable | Anything that changes the document's hash, and moves of nodes. Selection, focus, the open panel and the overlay are not |
| Coalescing | Consecutive `updateConfig` on one node and one field within 800 ms are one patch; so is a drag |
| Bound | 200 patches. Loading a document, or accepting the server's version after a conflict, clears both stacks |
| A compound change | Deleting a node removes its edges, and removing a `switch` case removes that port's edges, in one patch |
| Ids | `newNodeId(typeId, taken)`: the type's id and the lowest free number. A pasted node gets a new id, and references among the pasted nodes are rewritten to the new ids; references to nodes outside the paste are kept and may show as findings |

### 3.2 Connecting

`connect(request)` answers a `ConnectionVerdict` before React Flow draws the edge.

```
allowed(source, sourcePort, target, kind):
  source != target, and no edge with the same (source, port, target)
  the source has that port:   outputPorts(type, config) from catalogue.ts (static ports, configured ports, the error port when onError.action is 'branch')
  the target accepts an input: hasInput(type); and not a second edge into an input that does not allow several
  the port's data type is compatible with the target's input:   compatible(from, to)
  by kind:
    flow    : no edge that closes a cycle outside a loop body; not across a container's boundary
    agent   : one end is the agent node; the other is an attachment; the port is the one the attachment's type belongs to
    team    : what settings.pattern allows (a tree from the lead, a chain, …)
    context : within one lane; the stage order
```

A refusal carries a message key, announced and shown beside the pointer. The keyboard path is the same function: `startConnecting` on a focused node's port, arrow keys or a searchable list to choose the target, `completeConnecting`.

## 4. Keeping a draft in step

*Moved*: `canvas/useDraftSync.ts`, `canvas/draftSource.ts`.

```ts
export type SyncStatus = 'saved' | 'pending' | 'saving' | 'conflict' | 'offline' | 'failed';
export const autosaveDelayMs = 1500;
export const offlineRetryMs = 10_000;
```

```mermaid
stateDiagram-v2
    saved --> pending: an edit
    pending --> saving: 1.5 s without an edit, or a test run or publication is asked for
    saving --> saved: 200, and no edit since
    saving --> pending: 200, and edits since
    saving --> conflict: 409
    saving --> offline: no answer
    saving --> failed: 4xx other than 409, 5xx
    offline --> saving: every 10 s, and when the browser reports it is online
    conflict --> saved: the person chose
    failed --> saving: the person retries
```

| Topic | Design |
|---|---|
| The base | The hash the server gave for the last accepted save. Every `PUT` sends it as `baseHash` |
| One save at a time | A save in flight is never overtaken. Edits made meanwhile are sent in the next |
| Local safety | The current document and its base hash are written to IndexedDB, keyed by design, on every change that is pending, and removed when saved. On opening a design, a local copy whose base equals the server's current hash is offered as "unsaved changes from last time"; one whose base differs is offered as a conflict |
| Conflict | The answer carries the server's draft. The panel shows `diffCanvases(mine, theirs)` by node, and offers: keep mine (save again with the new base), take theirs (load it; my version goes to the clipboard as JSON), or choose node by node where the two changed different nodes. Two changes to one node cannot be merged automatically |
| The lock | Taken on open, renewed every 60 seconds, released on close and on `pagehide`. A canvas opened while another person holds it is read-only, with their name, and listens to the draft's event stream to follow their saves |
| Leaving | With a pending save, the route change waits for it; closing the tab asks |
| The hash | The client does not compute it. It only stores what the server answers |

## 5. The catalogue drives the canvas

*Moved*: `canvas/catalogue.ts`. The client has no list of node kinds.

| Function | From the catalogue item | Gives |
|---|---|---|
| `outputPorts(type, config)` | `outputs`, `configuredOutputs` (a pointer into `config` whose items each add a port), and `onError` | The handles on the right of a node |
| `inputPort(type)`, `hasInput(typeId)` | `inputs` | The handle on the left |
| `outputValues(type, config)` | `outputValues`, `configuredValues` | What the reference picker offers for this node |
| `defaultConfig(type)` | The schema's defaults | A new node's configuration |
| `isContainer(type)` | `role` | Which visual type |
| `exhaustedTypes(kind, present)` | `repeatable` | Which palette entries are spent |
| `layoutHint(type)` | `uiHints` | Width, icon, the lane of a context node, the port side of an attachment |

The moved file special-cases four pipeline types by name (`begin`, `parser`, `chunker.*`, `indexer`). Those cases become `uiHints` of the catalogue, and the constant `pipelineTypes` is deleted. `WebKnowsNoNodeKindTests` fails on a node type's id in the client's source outside test fixtures, apart from `begin` and `agent`, which the layouts of two kinds anchor on.

### 5.1 The panel

`NodeConfigPanel` renders `configSchema` with `SchemaForm`. A field's widget is chosen by annotation.

| Annotation | Widget |
|---|---|
| `x-accepts: template` | `TemplateEditor`: text with reference chips, the picker on `{{` or a button, a preview against the last test run's values |
| `x-accepts: reference` | `ReferenceInput`: a literal of the field's type, or one reference |
| `x-accepts: rule` | `RuleBuilder`: rows of left, operator and right, grouped by all and any |
| `x-accepts: credential` | A select of credentials of the accepted kinds, and "new" for an administrator |
| `x-accepts: design:<kinds>` | A select of the solution's designs of those kinds, with "create" |
| `x-accepts: catalogue:<kind>` | A select over the catalogue route for that kind |
| `x-accepts: model:<kind>` | `ModelPicker`: routes and defaults first, then models by connection, with price and capabilities |
| `x-editor: fields` | The field list editor that an `extract` node and a structured output share: name, type, required, description, choices |
| `x-editor: cron`, `duration`, `code`, `json`, `secret` | Their editors. `secret` is write-only |
| `x-visible-when` | Hides the field unless the rule over its siblings holds |
| `x-options-from` | Loads choices from a catalogue route, for instance the chunkers of the bound Prism-RAG |

A panel edit calls `updateConfig(id, config)`. Validation of the changed node runs at once (section 6).

### 5.2 The reference picker

`VariablePicker` offers, for the field being edited: the system variables; the declared conversation and environment entries; and the outputs of each node that can reach the current one, marked "always" where it dominates and "sometimes" where it does not (L03, section 2.3). Entries whose type the field does not accept are shown disabled with the reason, not hidden, so that a builder learns why. The reach computation is the same dominator analysis as the server's, in `validation/reach.ts`, recomputed when edges change.

## 6. Validation in the client

`canvas/validation/` holds passes 1 to 4 under the codes of `rules.generated.ts`.

| Trigger | Runs |
|---|---|
| A change of one node's configuration | Passes 3 and 4 for that node |
| A change of edges, or adding or removing a node | Pass 2, and pass 4 for every node whose reach changed |
| Loading | All four |
| After each accepted save | `POST …/draft:validate` for passes 5 to 7; the answer is kept as `serverIssues`, with the hash it is for |

`ChecklistPanel` shows the union: the client's findings for passes 1 to 4, and the server's for 5 to 7 while their hash is the saved one, greyed out as "checking" otherwise. Publish is enabled when there is no error and the server's findings are for the current hash.

## 7. Layout

| Kind | Rule |
|---|---|
| `flow` | Free. "Tidy" runs dagre left to right in a web worker, and is one undoable command |
| `agent` | The agent node in the centre. Attachments are placed on the side of their port: tools right, context left, guardrails above, skills and sandbox below, delegates and handoffs far right. Positions are computed, and a builder may still move a node |
| `team` | By pattern: a tree from the lead, a row for a sequence, a fan for concurrent members, a ring around the manager for a group |
| `context` | Two horizontal lanes. Ingestion: datasets at the left, each route a row, stages in columns in their fixed order, so that a missing stage is a visible gap. Retrieval: strategies in a row beneath |

Rendering is bounded: React Flow's `onlyRenderVisibleElements`, node cards memoised on (data, selected, run state), and the minimap drawn from positions alone. The benchmark of STU-PERF-1 runs in the browser tier.

## 8. Streams

`api/sse.ts`: one reader over `fetch`, since the native event source cannot send a `POST` body or headers.

```ts
export interface ServerEvent<T = unknown> { id?: string; event: string; data: T; }

export function openStream<T>(request: () => Request, handlers: {
  onEvent(e: ServerEvent<T>): void; onOpen?(): void; onClose?(reason: 'done' | 'reconnect' | 'error'): void;
}, options?: { signal?: AbortSignal; maxRetries?: number }): { close(): void };
```

| Topic | Design |
|---|---|
| Parsing | By line, over a streamed UTF-8 decoder, tolerant of a chunk that splits a line or a character |
| Resumption | The last non-empty `id` is kept. On a dropped connection, or the `reconnect` event, the request is made again as a `GET` of the run's events with `Last-Event-ID`; after 0.5, 1, 2, 4 and then 8 seconds, with jitter, up to `maxRetries` |
| A `POST` that streams | Is never repeated. The first event, `run.started`, gives the run's identifier; a reconnection goes to `GET /runs/{run}/events` |
| Ending | The stream is done at `run.completed`, `run.failed` or `run.cancelled`, and at `run.suspended` for a run that waits on someone else. A run that waits on this user stays attached |
| Back-pressure | Deltas are appended to a buffer and flushed to state once per animation frame, so that a fast model does not render once per token |

## 9. Run state and the overlay

*Moved*: `lib/runState.ts`.

```ts
export type RunStatus = 'idle' | 'running' | 'waiting' | 'succeeded' | 'failed' | 'cancelled' | 'expired';
export interface RunState {
  status: RunStatus; runId?: string; content: string; reasoning?: string;
  nodes: Record<string, NodeRunState>; tools: ToolCall[]; pending: PendingRequest[];
  citations?: Citations; usage?: Usage; error?: { code: string; message: string; retryable: boolean };
  events: ServerEvent<RunEvent>[];                      // kept for the timeline, bounded to the last 2,000
}
export function applyRunEvent(state: RunState, event: ServerEvent<RunEvent>): RunState;      // pure
```

`applyRunEvent` is a pure reducer over the events of L09, section 4. The same function builds the chat view, the test pane and the overlay, and the same function replays a finished run from `GET /runs/{run}/events?follow=false`. Its tests are tables of event sequences and expected states, including a reconnection in mid-answer (`message.snapshot` replaces `content`).

| `NodeRunState` | Drawn as |
|---|---|
| `status`: `pending`, `running`, `waiting`, `succeeded`, `failed`, `skipped` | The node card's border and a status icon; a spinner while running |
| `port` | The edge of that port is drawn as taken |
| `durationMs`, `usage`, `retries` | A footer on the card |
| `activations` | A count, for a node inside a loop; the panel lists each |

`RunOverlay` sets `runStates` in the canvas store from the reducer's `nodes`. Opening a node during or after a run shows its record from `GET /runs/{run}/trace`, fetched for that node on demand: inputs, outputs, and for an agent node its steps.

A run is always shown on the canvas of the version it ran, loaded read-only from `GET …/versions/{n}`; a test run of a draft is shown on the draft, which is locked against edits while the run is in progress.

## 10. Capabilities and absence

`app/capabilities.ts` reads `GET /catalog/capabilities` once for a workspace and provides it by context.

| Without | The client |
|---|---|
| `context` | Has no Context area in the navigation and registers none of its routes (they are in a lazy chunk that is never requested); offers no context kind of design, no search app, no gallery template that requires it |
| `sandbox` | Shows `code` nodes and code tools disabled, with the reason and, for an administrator, a link to the sandbox settings |
| A plane that is down | Shows a banner from the health route; the screens that need it show their error state with a retry, and the canvas stays editable |

## 11. Security in the client

| Rule | How it is held |
|---|---|
| No credential in script | The session is an `HttpOnly` cookie. The forgery token is read from a cookie and sent as a header by `api/client.ts`, the only place that calls `fetch` |
| Content is inert | `MarkdownView` uses a schema that allows a fixed list of elements and attributes, drops raw HTML, and rewrites links to open without opener or referrer. Nothing sets inner HTML from data. `HostileContentTests` renders a corpus of injection strings and asserts no element outside the list, no event handler attribute and no `javascript:` address |
| A secret field | Uncontrolled and write-only: its value goes into the request and is not put in any store or query cache |
| The embedded pages | A separate bundle that imports nothing from the application shell, and talks only to `/public/apps/{token}` |
| Policy | The host sends a content security policy with script from self only and no inline script; the build emits no inline script |

## 12. Tests

| Tier | Covers | With |
|---|---|---|
| Unit | `canvasSerializer`, `catalogue`, the store's commands and undo, `reach`, the validation passes, `applyRunEvent`, the stream parser | Vitest |
| Component | Palette, panel, pickers, checklist, conflict panel, chat, inbox | Testing Library, with a mock server generated from the OpenAPI description |
| Parity | The client's findings equal the server's on the golden documents | The fixtures of `ValidatorParityTests`, shared as JSON |
| Accessibility | Every screen and the canvas's keyboard paths | axe, and scripted keyboard journeys |
| Contract | The client requests only described paths, with described shapes | `WebUsesPublicApi.test.ts`, moved |
| Browser | The two timed journeys; a 500-node canvas; hostile content | A browser driver, against the end-to-end host |
