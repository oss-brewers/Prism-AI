# L10 — Web Client

The low-level design of `prism-studio-web`, the client that [design 12](../design/12-user-interface.md) specifies: its stack and structure, how it talks to Studio, its design-system layer, forms, the canvas, direct manipulation, streams, run state, its mock server, security, and how it is built, served and tested.

**Owner's decision, 2026-12-25.** The client is written for Studio in React and TypeScript. It is not Prism-RAG's client moved; this document replaces the earlier version of L10 that described that move. The engineering of the canvas store, draft synchronisation, the stream reader and the run-state reducer is kept from that version, now as Studio's own design.

## 1. Stack

| Concern | Library | Use |
|---|---|---|
| Language | TypeScript 5.9, `strict`, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes` | No `any` outside generated code; a lint rule holds it. Version 5.9 because `openapi-typescript` 7 and `typescript-eslint` 8 do not yet accept a later one; the move to 7 waits for them |
| View | React 19 | Function components; Suspense for route and data boundaries |
| Build | Vite 8 with `@vitejs/plugin-react` | Two entries: the application (`index.html`) and the embedded chat (`embed.html`) |
| Components | Fluent UI 9 (`@fluentui/react-components`, `@fluentui/react-icons`) | Behind Studio's own layer, `src/ui` (section 4) |
| Routing | React Router 8, data routers | Lazy routes, by area |
| Server state | TanStack Query 5 | Query keys carry the workspace (section 3.4) |
| Client state | Zustand 5 | A store for each open canvas, one for the command palette, one for preferences; nothing else is global |
| API types | `openapi-typescript` 7 over `openapi/v1.json`; `openapi-fetch` | Generated at build; a request to an undescribed path does not compile |
| Forms | `react-hook-form` 7 with `zod` 4 schemas | Ordinary forms (section 5) |
| Schema forms | `@rjsf/core` 6 with Studio's Fluent widgets | A node's panel, from its configuration schema (section 6.6) |
| Canvas | `@xyflow/react` 13; `@dagrejs/dagre` 3 in a web worker | Section 6 |
| Drag and drop beyond the canvas | `@dnd-kit/core` and `@dnd-kit/sortable` | Reordering, with its keyboard sensor (section 7) |
| Long lists | `@tanstack/react-virtual` 3 | Grids over 200 rows; the run timeline |
| Text | i18next 27 with `react-i18next`; `react-markdown` 10 with `rehype-sanitize`; Shiki 4, loaded on demand | Section 11 |
| Charts | Recharts 3, themed from the tokens | Usage |
| Shortcuts | `tinykeys` 4 | Section 8 |
| Mock server | MSW 3 | Section 10 |
| Tests | Vitest 5, Testing Library, `vitest-axe`, Playwright 1.66 | Section 14 |

Versions are pinned in `package.json` and locked by `package-lock.json`; `npm ci` is the only install a build runs. Each dependency's licence is checked by the product's `scan` target from the lock file, as the .NET packages are: a package in the bundle must have a licence on `build/licences.allow.json`, its SPDX expression read as one of an `OR` and all of an `AND`; a package that only the build and the tests use is listed with its licence and never fails the scan.

## 2. Structure

```
src/Web/
  package.json  tsconfig.json  vite.config.ts (Vitest's settings too)  playwright.config.ts  eslint.config.js
  index.html  embed.html
  public/                      icons, the manifest
  src/
    main.tsx                   the application's entry
    embed.tsx                  the embedded chat's entry: imports nothing from app/ or features/
    app/                       App, providers, router, the shell with its data, guards, capabilities, commands
    api/                       client.ts, problems.ts, keys.ts, schema.gen.ts (generated), pending.ts, hooks/ (one file per area), sse.ts
    ui/                        Studio's design-system layer over Fluent UI (section 4)
    forms/                     useStudioForm, field components, server-error mapping
    canvas/                    document, store, commands, catalogue, connect, layout/, validation/, sync/, overlay, FlowCanvas, NodeCard,
                               Palette, ConfigPanel, widgets/, Outline
    features/                  home, auth, solutions, designs, apps, chat, inbox, runs, catalogue, context, operate, settings, admin, account
    lib/                       runState.ts, format.ts, time.ts, announce.ts, storage.ts, preferences.ts, urlState.ts, match.ts,
                               problemMessages.ts, webauthn.ts
    i18n/                      en-GB.json (the catalogue), i18n.ts
    mocks/                     MSW handlers and their in-memory database (section 10)
    test/                      render helpers, fixtures, the hostile corpus
  e2e/                         Playwright journeys
```

| Rule | How it is held |
|---|---|
| A feature imports from `api`, `ui`, `forms`, `canvas` and `lib`, never from another feature | An ESLint `no-restricted-imports` zone for each feature folder |
| Only `api/client.ts` calls `fetch` | A lint rule over the rest of `src` |
| Only `ui/` imports from `@fluentui/react-components` | A lint rule; `ui/` re-exports the primitives features may use as they are |
| The embedded entry stays apart | A test over the build's module graph: nothing under `embed` reaches `app/` or `features/` other than `features/chat/conversation` |

## 3. Talking to Studio

### 3.1 The client

`api/client.ts` wraps `openapi-fetch` over the generated `paths` type.

```ts
export interface ApiErrorShape { status: number; code: string; title: string; detail?: string; retryable: boolean;
  traceId?: string; errors?: { field: string; code: string; message: string }[]; details?: Record<string, string>;
  retryAfterSeconds?: number; }
export class ApiError extends Error { constructor(readonly problem: ApiErrorShape) { super(problem.detail ?? problem.title); } }

export const api: Client<paths & pendingPaths>;      // the only caller of fetch
export function configureClient(options: { baseUrl?: string; workspace: () => string | undefined;
  credential?: () => string | undefined }): void;
```

| Topic | Design |
|---|---|
| Credentials | The session cookie (`credentials: 'same-origin'`). The forgery token is read from its readable cookie and sent as `X-CSRF-Token` on every method that is not safe. In development, before sign-in exists (T4.1), `credential()` may give a development key from the environment or the developer's local settings, sent as a bearer; a production build strips the option |
| Problems | Any non-2xx with `application/problem+json` becomes an `ApiError`; `Retry-After` is parsed into `retryAfterSeconds`; a response that is not a problem becomes `studio.internal` with the status |
| Idempotency | A create sends `Idempotency-Key`, generated once per form submission and kept across its retries |
| Versions | A read keeps the response's `ETag`; an update sends `If-Match`; `412` and `409` reach the caller as their codes |
| Cancellation | Every query passes TanStack Query's `signal` |
| Base | Same origin in production; in development Vite proxies `/api`, `/.well-known` and `/openapi` to the host (`VITE_STUDIO_HOST`, default `http://localhost:5080`) |

### 3.2 Types

`npm run api:types` runs `openapi-typescript ../../openapi/v1.json -o src/api/schema.gen.ts`, and `prebuild` runs it, so that a build always uses the committed description. Routes that design 08 lists (L09 fixes their shapes) and Studio does not serve yet are typed by hand in `api/pending.ts` in the same `paths` form, each with the work package that will serve it, and listed again as data for the mock server; the compiler holds the two in step. `PendingRoutes.test.ts` fails when a pending route appears in `v1.json` (it is then moved out of `pending.ts`), when `pending.ts` names one that design 08 does not, or when the package that serves one is done.

The Context area's requests to Prism-RAG go through Studio's forwarding route (L06, section 7.2), `…/context/{binding}/` followed by Prism-RAG's own path, whole, under `/rag/v1` (`…/context/main/rag/v1/datasets`). Their types are generated by `npm run api:context-types` from Prism-RAG's published description into `api/context.gen.ts`; the mock server answers the same paths, and the contract test reads them.

### 3.3 Hooks

One file for each area in `api/hooks/`: `useRuns`, `useRun`, `useStartRun`, `usePolicy`, `useSavePolicy`, `useKeys`, `useCreateKey`, …, each typed from the paths. A hook decides its cache time, its invalidations and, for a mutation that people expect to see at once, its optimistic update with rollback.

| Mutation | Optimistic | Invalidates |
|---|---|---|
| Rename, reorder, toggle | Yes | The object, its list |
| Decide or answer an inbox item | Yes: the item leaves the list | Inbox, the run |
| Save the policy | No (the server may refuse) | Policy, provisioning |
| Start a run | No | Runs of the app |
| Make a key or token | No | Keys |

### 3.4 Keys and the workspace

`api/keys.ts` builds every query key as `[workspace, area, ...parts]`. Switching workspace clears the cache of the previous one. The workspace comes from the route (`/w/:workspace/...`) through `useWorkspace()`, never from storage.

## 4. The design-system layer

`src/ui/` composes Fluent UI into the patterns of design 12, section 5. A feature uses these and not Fluent's primitives directly, so that a pattern changes in one place.

| Component | Built on | Pattern |
|---|---|---|
| `AppShell`, `TopBar`, `NavRail`, `WorkspaceSwitcher` | `Nav`, `Toolbar`, `Menu`, `Avatar` | 4.1 |
| `Page`, `PageHeader`, `Breadcrumbs` | `Breadcrumb`, `Title1` | One primary action; overflow |
| `DataTable` | `DataGrid`, `@tanstack/react-virtual` | Sorting, selection, row menu, skeleton rows, empty and error states; columns resizable and reorderable (section 7) |
| `FilterBar`, `FilterChip`, `SearchBox` | `SearchBox`, `Tag` | Filters in the address through `useUrlState` |
| `BulkBar` | `Toolbar` | Replaces the filter bar while rows are selected |
| `SidePanel` | `InlineDrawer` / `OverlayDrawer` by width | Resizable, closed with Escape |
| `SplitView` | CSS grid and `ResizeHandle` | List and detail; sizes kept per person |
| `StatusBadge` | `Badge` with an icon | One map from a state to icon, word and colour |
| `EmptyState`, `ErrorState`, `Skeletons` | `Text`, `Button`, `Skeleton` | 5.1 |
| `ConfirmDialog`, `TypeToConfirmDialog`, `OneTimeSecretDialog` | `Dialog` | 5.4 |
| `Toaster`, `useNotify` | `Toaster` | One at a time; Undo |
| `InlineEdit` | `Input` | Enter saves, Escape cancels |
| `SortableList` | `@dnd-kit/sortable` | Drag handle, keyboard sensor, announcements |
| `DropZone`, `useWindowFileDrag` | native drag events | Appears only while files are dragged over the window; refuses wrong types before release |
| `HoverCard` | `Popover` with delay | Summaries of references |
| `ContextMenu` | `Menu` with `positioning: target` | Right-click, Shift+F10 and the overflow button open the same menu |
| `CommandPalette` | `Dialog`, `Combobox` | Section 8 |
| `CodeBlock`, `MarkdownView` | Shiki, `react-markdown`, `rehype-sanitize` | Section 12 |
| `OperationCard` | `ProgressBar`, a step list | Followed operations (provisioning, deletion) |
| `Stat`, `Sparkline`, `Chart` | Recharts | Usage |

Theme: `ui/theme.ts` builds light, dark and high-contrast themes from Studio's brand ramp with `createLightTheme` and `createDarkTheme`; the high-contrast theme maps to forced colours. A preference (`light`, `dark`, `high-contrast`, `system`) is kept in local storage and follows `prefers-color-scheme` when `system`. Spacing, radii and typography come from the tokens only; a lint rule refuses colour literals in `features/` and `canvas/`.

## 5. Forms

`forms/useStudioForm(schema, options)` wraps `react-hook-form` with a `zod` resolver.

| Topic | Design |
|---|---|
| When it validates | On blur, then on change once a field has been left; on submit |
| Server errors | An `ApiError` with `errors[]` sets each field's error by its path (the server's `field` is a dotted path, mapped to the form's names); errors without a field show in the form's summary; the first field with an error is focused |
| Dirty state | The submit button is enabled when the form is dirty and valid; leaving a dirty form asks (`useBlocker`) |
| Recovery | The values of an unsubmitted form are kept in session storage under the route and restored on reload; a secret field is never kept |
| Secrets | `SecretField` is uncontrolled: its value is read at submit, sent, and the input cleared; it never enters the form's state |
| Submission | One `Idempotency-Key` per submission, reused by its retries |

## 6. The canvas

### 6.1 The document

```ts
export type CanvasKind = 'agent' | 'team' | 'flow' | 'context';
export interface CanvasNodeDocument { id: string; type: string; name?: string; config?: Record<string, unknown>; body?: CanvasGraphDocument; }
export interface CanvasEdgeDocument { from: string; to: string; port?: string; }
export interface CanvasGraphDocument { nodes: CanvasNodeDocument[]; edges: CanvasEdgeDocument[]; }
export interface CanvasDocument extends CanvasGraphDocument {
  schemaVersion: string; kind: CanvasKind; settings?: Record<string, unknown>;
  variables?: CanvasVariables; layout?: Record<string, LayoutEntry>;
  [extra: string]: unknown;                                   // unknown properties are kept and written back
}
export type StepNode = Node<StepData, 'step' | 'container' | 'hub'>;
export type LinkEdge = Edge<LinkData>;
export const defaultPort = 'default', errorPort = 'error', defaultInput = 'in';
export const reservedIds = new Set(['sys', 'conv', 'env', 'loop', 'item']);
```

The store holds React Flow's nodes and edges and derives the document on demand with `document()`, so that what is drawn has one source. `canvas/serializer.ts` converts both ways, tested by round-trip fixtures: a document read and written back is equal in canonical form, unknown properties included.

### 6.2 The store

One store for each open canvas, `createCanvasStore(content, catalogue)`, provided by context.

```ts
export interface CanvasState extends CanvasContent {
  catalogue: ReadonlyMap<string, NodeType>;
  selection: ReadonlySet<string>; focused: string | null; configOpen: string | null; connecting: ConnectionDraft | null;
  dragging: PaletteDrag | null;                                    // a palette item over the canvas
  past: Patch[]; future: Patch[];
  revision: number; savedRevision: number;
  issues: readonly ChecklistItem[]; serverIssues: { forHash: string; items: readonly ChecklistItem[] } | null;
  runStates: Readonly<Record<string, NodeRunState>>;
  readOnly: false | 'locked' | 'running' | 'narrow' | 'version';
  // commands
  addNode, insertOnEdge, attach, removeNodes, removeEdges, connect, duplicate, copy, paste, updateConfig, rename,
  moveBy, setPositions, tidy, updateSettings, updateVariables, undo, redo;
  // view
  select, focus, openConfig, startConnecting, completeConnecting, cancelConnecting, setRunStates, markSaved, setIssues;
}
```

| Rule | Detail |
|---|---|
| Undoable | Anything that changes the document's hash, and moves of nodes; selection, focus, the panel and the overlay are not |
| Coalescing | Consecutive `updateConfig` on one field of one node within 800 ms are one patch; so is a drag |
| Bound | 200 patches; loading a document, or taking the server's version after a conflict, clears both stacks |
| Compound changes | Deleting a node removes its edges in the same patch; removing a `switch` case removes that port's edges |
| Ids | `newNodeId(typeId, taken)`: the type's id and the lowest free number. A pasted node gets a new id and references among the pasted nodes are rewritten |
| Read-only | A store in any read-only mode refuses commands, and the toolbar says why |

### 6.3 Connecting

`connect(request)` answers a `ConnectionVerdict` before an edge is drawn, for the pointer and the keyboard alike.

```
allowed(source, sourcePort, target, kind):
  source != target, and no edge with the same (source, port, target)
  the source has the port: outputPorts(type, config) from catalogue.ts (static, configured, and error when onError.action is 'branch')
  the target accepts an input: hasInput(type); not a second edge into an input that does not allow several
  the port's data type is compatible with the input's: compatible(from, to)
  by kind:
    flow    : no edge that closes a cycle outside a loop body; not across a container's boundary
    agent   : one end is the hub; the other an attachment on the port of its type
    team    : what settings.pattern allows
    context : within one lane, in the stage order
```

While a connection is drawn, every handle is classed by the verdict it would get: fitting handles enlarge, others dim and carry the refusal's message key as their title.

### 6.4 The catalogue drives the canvas

`canvas/catalogue.ts` holds no list of node kinds.

| Function | From the catalogue item | Gives |
|---|---|---|
| `outputPorts(type, config)` | `outputs`, `configuredOutputs`, `onError` | Handles on the right |
| `inputPort(type)`, `hasInput(type)` | `inputs` | The handle on the left |
| `outputValues(type, config)` | `outputValues`, `configuredValues` | What the reference picker offers |
| `defaultConfig(type)` | The schema's defaults | A new node's configuration |
| `visualType(type)` | `role` | `step`, `container` or `hub` |
| `exhaustedTypes(kind, present)` | `repeatable` | Spent palette entries |
| `uiHints(type)` | `uiHints` | Width, icon, a context node's lane, an attachment's side |

`WebKnowsNoNodeKind.test.ts` fails on a node type's identifier in the source outside fixtures, apart from `begin` and `agent`, on which two kinds' layouts anchor.

### 6.5 Layout

| Kind | Rule |
|---|---|
| `flow` | Free. "Tidy" runs dagre left to right in a web worker and is one undoable command |
| `agent` | The hub in the centre; attachments on the side of their port: tools right, context left, guardrails above, skills and sandbox below, delegates and handoffs far right. Positions are computed, and a builder may still move a node |
| `team` | By pattern: a tree, a row, a fan, a ring |
| `context` | Two lanes: ingestion (datasets left, stages in their fixed columns, so that a missing stage is a visible gap) and retrieval beneath |

Rendering is bounded: `onlyRenderVisibleElements`, node cards memoised on (data, selected, run state), the minimap drawn from positions alone. STU-PERF-1's benchmark runs in the browser tier.

### 6.6 The panel

`ConfigPanel` renders the node's `configSchema` with `@rjsf/core` and Studio's widgets, chosen by annotation.

| Annotation | Widget |
|---|---|
| `x-accepts: template` | `TemplateEditor`: text with reference chips; the picker on `{{` or a button; a preview against the last test run's values |
| `x-accepts: reference` | `ReferenceInput`: a literal of the field's type, or one reference |
| `x-accepts: rule` | `RuleBuilder`: rows of left, operator and right, grouped by all and any; rows reorderable by drag |
| `x-accepts: credential` | A select of credentials of the accepted kinds, and "New" for an administrator |
| `x-accepts: design:<kinds>` | A select of the solution's designs of those kinds, with "Create" |
| `x-accepts: catalogue:<kind>` | A select over the catalogue route for that kind, withheld items disabled with their rule |
| `x-accepts: model:<kind>` | `ModelPicker`: routes and defaults first, then models by connection, with capabilities and a typical call's price |
| `x-editor: fields` | The field list editor (a structured output, an extraction), reorderable by drag |
| `x-editor: cron`, `duration`, `code`, `json`, `secret` | Their editors; `secret` is write-only |
| `x-visible-when` | Hides the field unless the rule over its siblings holds |
| `x-advanced` | Places the field in the collapsed "Advanced" section |

A panel edit calls `updateConfig(id, config)`, and validation of that node runs at once.

### 6.7 The reference picker

`VariablePicker` offers the system variables, the declared conversation and environment entries, and the outputs of each node that can reach the current one, marked "always" where it dominates and "sometimes" where it does not. Entries the field cannot accept are shown disabled with the reason. Reach is the server's dominator analysis, in `validation/reach.ts`, recomputed when edges change.

### 6.8 Validation in the client

`canvas/validation/` holds passes 1 to 4 under the codes of `rules.generated.ts`.

| Trigger | Runs |
|---|---|
| One node's configuration changes | Passes 3 and 4 for that node |
| Edges change, or a node is added or removed | Pass 2, and pass 4 for every node whose reach changed |
| Loading | All four |
| After each accepted save | `POST …/draft:validate` for passes 5 to 7, kept as `serverIssues` with the hash they are for |

The checklist shows the union: the client's findings, and the server's while their hash is the saved one ("checking" otherwise). Publish is enabled when there is no error and the server's findings are for the current hash.

### 6.9 Keeping a draft in step

```ts
export type SyncStatus = 'saved' | 'pending' | 'saving' | 'conflict' | 'offline' | 'failed';
export const autosaveDelayMs = 1500, offlineRetryMs = 10_000;
```

![The states of a draft's synchronisation with the server](images/draft-sync.svg)

| Topic | Design |
|---|---|
| The base | The hash the server gave for the last accepted save; every `PUT` sends it as `baseHash` |
| One save at a time | A save in flight is never overtaken; edits made meanwhile go in the next |
| Local safety | The document and its base hash are written to IndexedDB on every pending change and removed when saved. On opening, a local copy whose base is the server's current hash is offered as "Unsaved changes from last time"; one whose base differs is offered as a conflict |
| Conflict | The answer carries the server's draft. The conflict panel shows `diffCanvases(mine, theirs)` by node and offers: keep mine, take theirs (mine to the clipboard as JSON), or choose node by node where we changed different nodes |
| The lock | Taken on open, renewed every 60 s, released on close and `pagehide`. A canvas another person holds opens read-only with their name and follows their saves through the draft's event stream |
| Leaving | A pending save is waited for on a route change; closing the tab asks |
| The hash | Never computed in the client; only stored from the server's answers |

### 6.10 The outline

`canvas/Outline` renders the graph as a tree: each node with its connections as children, each editable (rename, open, connect to…, delete) from the keyboard. It is the canvas for a screen reader, and the same commands drive it (STU-CNV-7).

## 7. Direct manipulation

| Interaction | Implementation |
|---|---|
| Palette to canvas | Palette items are HTML5 drag sources carrying `application/x-prism-node-type`. `FlowCanvas` handles `dragover` to set `dragging` (a ghost card at the projected position, the drop target computed by hit-testing: empty space, an edge, the hub) and `drop` to call `addNode`, `insertOnEdge` or `attach`. Enter on a focused palette item calls the same command at the focused place |
| Insert on an edge | While dragging, the edge under the pointer is highlighted when the type has an input and a fitting output; dropping splits it in one patch |
| Connect | React Flow's connection line, with `isValidConnection` bound to `connect`'s verdict; the keyboard path opens a `Combobox` of targets classed by verdict |
| Move and select | React Flow's drag and marquee; alignment guides computed against the nodes in view (centre and edges within 6 px); snap to an 8 px grid; Alt-drag duplicates; Shift constrains |
| Reorder lists | `SortableList` over `@dnd-kit/sortable` with the pointer and keyboard sensors; on drop, an optimistic reorder and the mutation; Alt+↑/↓ and the menu's Move up/down call the same `move(from, to)` |
| Grid columns | Drag to reorder and resize; kept per person and grid |
| Files | `useWindowFileDrag` counts `dragenter`/`dragleave` on the window to show drop zones only while files are dragged; each `DropZone` declares accepted types and a size limit, and says what will happen; a wrong type shows "Can't drop here" before release. Every zone has a Browse button |
| Paste | `Ctrl V` on the canvas reads `text/plain` and accepts a design document or the client's own copy format (`application/x-prism-nodes+json` mirrored as JSON text) |
| Announcements | `lib/announce.ts` writes to a polite live region: "Moved Lookup order", "Connected Agent to Lookup order", "Moved item 3 to position 1" |

## 8. Commands and shortcuts

A registry, `app/commands.ts`: a feature registers commands with `useCommand({ id, title, keywords, shortcut, when, run })` while it is mounted; global commands (navigation, create, switch workspace, theme) are always there. The palette (`Ctrl K`) lists them with objects found by `GET /search`† (and, until it exists, the client-side search over cached lists), filtered by `when` (permission, capability, context). `tinykeys` binds shortcuts from the same registry, so that `?` shows exactly what works on the screen. A shortcut is ignored while focus is in a text field, except Escape and the palette's.

## 9. The shell, routes and guards

| Piece | Design |
|---|---|
| Routes | A data router with lazy route modules by area: `/sign-in`, `/me`, `/admin/*`, and `/w/:workspace/*` with Home, Build, Apps, Inbox, Runs, Catalogue, Context, Operate, Settings |
| Guards | `RequireSession` (to `/sign-in?return=`), `RequireWorkspace` (the workspace exists and the person is a member), `RequireRole`, `RequireCapability`. A guard that fails for permission renders "You don't have access to this", never a blank |
| Capabilities | `GET /catalog/capabilities`† once per workspace; without `context` the Context routes are not registered and their chunk is never requested |
| The person | `GET /me`† gives the user, their workspaces and roles; in single tenancy mode the implicit owner |
| Preferences | Theme, density, navigation collapsed, panel sizes, grid columns, the last workspace and recent objects: a Zustand store persisted to local storage, in `lib/preferences.ts` so that `ui/` can keep a panel's size or a grid's columns without reaching up into `app/` |
| Errors | An error boundary per route renders `ErrorState` with Retry; an unexpected one reports its trace identifier |
| Health | `GET /system/health`† every 60 s; a degraded component shows the banner of design 12, section 4.1 |

## 10. The mock server

`src/mocks/` serves, with MSW, every pending route of `api/pending.ts` from an in-memory database seeded with a believable workspace (solutions, designs of each kind, apps, runs with events, inbox items, catalogue items, members). Handlers follow L09's shapes and problem codes, and simulate streams (server-sent events with a run's events at a typing pace), latency (200–800 ms) and failures on demand (`?mock-fail=<code>`).

| Mode | Command | Real routes | Pending routes |
|---|---|---|---|
| Against the host | `npm run dev` | Proxied to the host | Mocked |
| Without a host | `npm run dev:mock` | Mocked, from the same handlers | Mocked |
| Tests | Vitest and Playwright's mock project | Mocked | Mocked |
| The browser tier | Playwright against the end-to-end host | Real | Mocked in the page, until served |

When a route is served (its work package done), its type moves from `pending.ts` to the generated schema and its mock becomes a test double only; `PendingRoutes.test.ts` holds the two lists in step.

## 11. Text and languages

Every text is a key in `i18n/en-GB.json`, looked up with `t()`; a lint rule refuses a string literal in JSX outside tests. Numbers, dates, durations, currency and relative times are formatted by `lib/format.ts` with `Intl` in the person's locale. `TranslationCompleteness.test.ts` checks that every key used exists and every key in a catalogue is used. Layout uses logical properties so that a right-to-left language needs no code change.

## 12. Security in the client

| Rule | How it is held |
|---|---|
| No credential in script | The session is an `HttpOnly` cookie; the forgery token is read from its cookie by `api/client.ts` alone. The development bearer of section 3.1 is removed from production builds by a build-time flag, and a test of the built bundle fails if its code is present |
| Content is inert | `MarkdownView` allows a fixed list of elements and attributes, drops raw HTML, and rewrites links to open in a new tab without opener or referrer; nothing sets inner HTML from data. `HostileContent.test.tsx` renders a corpus of injection strings and asserts no element outside the list, no event handler attribute and no `javascript:` address (STU-SEC-6, STU-GOV-5) |
| Secrets | `SecretField` is uncontrolled and write-only; a one-time value (a new key) lives only in its dialog's state and is dropped on close |
| The embedded page | A separate bundle with its own entry that talks only to the public app routes, without the workspace's session |
| Policy | The host sends a content security policy with script and style from self only, no inline script, `frame-ancestors` from the embed token's origins for the embed page and `'none'` for the application; the build emits no inline script |
| Styles inserted at run time | Griffel, and Fluent's theme through it, insert `<style>` elements as components render, which `style-src 'self'` alone would refuse. Each page the host serves (`index.html` and `embed.html`) carries a meta element `csp-nonce`, whose build-time placeholder the host replaces with a nonce fresh for that response (16 random bytes, base64), and the page's policy becomes `style-src 'self' 'nonce-…'` for that nonce; nothing else in the policy changes, and script stays `'self'` only. `ui/styleRenderer.ts` reads the meta element and gives the nonce to Griffel's DOM renderer (`styleElementAttributes`), which `main.tsx` and `embed.tsx` pass to `RendererProvider`, so every style element carries it. A page without a nonce (development, tests) uses Griffel's own renderer. Since each response has its own nonce, a page is sent with `Cache-Control: no-store` and never cached; hashed assets keep their long-lived caching |

## 13. Performance

Code splitting by route and by heavy library (the canvas, Shiki, Recharts); the shell's chunk is kept under 250 KB compressed and each area's under 150 KB by `npm run size`, which fails the build. Lists over 200 rows are virtualised. Streaming deltas are buffered and flushed once per animation frame. React's compiler is on; components that render often (node cards, grid rows, messages) are pure functions of their props. Parts of the shell that are not needed at first paint load on demand: the command palette and the shortcuts dialog when first opened, the toaster just after the shell (toasts asked for earlier wait for it), the banners when one is shown, the navigation drawer on a narrow screen and the workspace switcher's search when it opens.

## 14. Streams and run state

`api/sse.ts` reads server-sent events over `fetch`, since the native event source cannot send a body or headers.

```ts
export interface ServerEvent<T = unknown> { id?: string; event: string; data: T; }
export function openStream<T>(request: () => Request, handlers: {
  onEvent(e: ServerEvent<T>): void; onOpen?(): void; onClose?(reason: 'done' | 'reconnect' | 'error'): void;
}, options?: { signal?: AbortSignal; maxRetries?: number }): { close(): void };
```

| Topic | Design |
|---|---|
| Parsing | By line over a streamed UTF-8 decoder, tolerant of a chunk that splits a line or a character |
| Resumption | The last non-empty `id` is kept; on a dropped connection or the `reconnect` event, `GET /runs/{run}/events` with `Last-Event-ID` after 0.5, 1, 2, 4 and then 8 s with jitter, up to `maxRetries` |
| A `POST` that streams | Is never repeated; the first event gives the run's identifier and a reconnection goes to the run's events |
| Ending | At `run.completed`, `run.failed`, `run.cancelled`, and `run.suspended` for a run that waits on someone else; one that waits on this person stays attached |
| Back-pressure | Deltas appended to a buffer and flushed to state once per animation frame |

`lib/runState.ts`:

```ts
export type RunStatus = 'idle' | 'running' | 'waiting' | 'succeeded' | 'failed' | 'cancelled' | 'expired';
export interface RunState {
  status: RunStatus; runId?: string; content: string; reasoning?: string;
  nodes: Record<string, NodeRunState>; tools: ToolCall[]; pending: PendingRequest[];
  citations?: Citations; usage?: Usage; error?: { code: string; message: string; retryable: boolean };
  events: ServerEvent<RunEvent>[];                              // the last 2,000, for the timeline
}
export function applyRunEvent(state: RunState, event: ServerEvent<RunEvent>): RunState;      // pure
```

One reducer builds the chat view, the test pane, the run page and the canvas overlay, and replays a finished run from its events. Its tests are tables of event sequences and expected states, including a reconnection in mid-answer.

## 15. Build and serving

| Command | Does |
|---|---|
| `npm ci` | Installs from the lock file |
| `npm run api:types` | Regenerates `schema.gen.ts` from `openapi/v1.json` |
| `npm run lint` | ESLint and `tsc --noEmit` |
| `npm test` | Vitest: unit and component tiers, with coverage |
| `npm run build` | Types, then Vite's build into `dist/`, then the size budget |
| `npm run e2e` | Playwright: the mock project, and with `STUDIO_E2E_HOST` the host project |

`build.ps1` gains `test-web`, `web-lint` and `web-build`, which run these; the pipeline runs them on every change under `src/Web` or `openapi/`. `Prism.Studio.Host` serves `dist/` under the role `design` from one fallback endpoint of the lowest order, not the static-file middleware, which steps aside once routing has chosen the fallback: hashed assets with long-lived caching, the pages never cached and each given its nonce (section 12), `index.html` for any other path under `/` that is not an API route (the fallback never answers `/api`, `/health`, `/.well-known` or `/openapi` with a page), and the content security policy of section 12. A missing asset and an unknown API path are both a `studio.not_found` problem.

## 16. Tests

| Tier | Covers | With |
|---|---|---|
| Unit | Serializer, catalogue, store commands and undo, connect verdicts, reach and validation passes, draft sync transitions, `applyRunEvent`, the stream parser, formatting, problem mapping | Vitest |
| Component | Every screen's states (design 12, section 7) against the mock server; the patterns of `ui/`; forms with server errors; drag and drop by pointer and keyboard | Testing Library, `user-event`, MSW |
| Accessibility | Every screen and dialog; the canvas's keyboard journeys. Contrast is left to the browser tier, since jsdom computes no colours | `axe-core`, called by `src/test/a11y.ts`, with `vitest-axe`'s matcher; scripted keyboard tests |
| Contract | The client requests only described or pending paths, with their shapes | `WebUsesPublicApi.test.ts`, `PendingRoutes.test.ts` |
| Security | Hostile content; secrets never in state; no development bearer in a production bundle | `HostileContent.test.tsx`, `Secrets.test.tsx`, a bundle scan |
| Parity | The client's findings equal the server's on the golden documents | The fixtures of `ValidatorParityTests` |
| Browser | The journeys of STU-UX-1 and STU-UX-2 timed; a 500-node canvas; streaming; the layout at each breakpoint; against the host only, its content policy (`ContentPolicyJourney`) and its passkey ceremonies with a real authenticator (`PasskeyJourney`) | Playwright, against the mock server and against the end-to-end host; Chromium's virtual authenticator |

`PasskeyJourney` (`e2e/passkey.spec.ts`) tries the passkey sign-in with a real authenticator rather than the stand-ins of the other tiers (`src/test/passkeys.ts` in Vitest, the scripted authenticator of `PasskeyFlowTests`): Chromium's virtual authenticator, added through the DevTools protocol's WebAuthn domain (CTAP2, built in, resident keys, user verification), answers the browser's ceremonies, and the host checks its attestation and assertions with ASP.NET Core Identity's passkey handler as it would a device's. The person signs in with a password, makes a passkey on the account page and is shown the recovery codes of a first second factor, signs out, signs in with the passkey alone (discoverable, no address) and again for the address typed, and removes the passkey, so that the account signs in with its password alone on the next run. It runs only in the project `host`, against a host in multi-tenant mode with a fixed bootstrap code, which makes the journey's account on a fresh database (`STUDIO_E2E_BOOTSTRAP_CODE`; `STUDIO_E2E_PASSKEY_EMAIL` and `STUDIO_E2E_PASSKEY_PASSWORD` name another account). WebAuthn takes `http://localhost` as a secure context, so the host runs over plain HTTP in Development:

```
docker run -d --name prism-studio-passkey-pg -e POSTGRES_USER=prism_owner -e POSTGRES_PASSWORD=prism-owner-dev -e POSTGRES_DB=prism -p 55439:5432 postgres:17-alpine
dotnet hosts/Prism.Studio.Migrator/bin/Debug/net11.0/Prism.Studio.Migrator.dll migrate --all --allow-insecure-transport --app-login prism_app
    # with Prism__Studio__Stores__PostgreSql__OwnerConnectionString=Host=localhost;Port=55439;Database=prism;Username=prism_owner;Password=prism-owner-dev
    # and Prism__Studio__Stores__PostgreSql__AppPassword=prism-app-dev
npm run build                                       # src/Web/dist, which the host serves
dotnet hosts/Prism.Studio.Host/bin/Debug/net11.0/Prism.Studio.Host.dll
    # with ASPNETCORE_URLS=http://localhost:5181, ASPNETCORE_ENVIRONMENT=Development, Prism__Studio__Host__Roles=all,
    # Prism__Studio__Host__PublicAddress=http://localhost:5181,
    # Prism__Studio__Stores__PostgreSql__ConnectionString=Host=localhost;Port=55439;Database=prism;Username=prism_app;Password=prism-app-dev,
    # Prism__Gateway__Stores__PostgreSql__AllowInsecureTransport=true, Prism__Agents__Stores__PostgreSql__AllowInsecureTransport=true,
    # Prism__Studio__Host__WebClient__Path=<src/Web/dist> and Prism__Studio__Identity__BootstrapCode=<code>
STUDIO_E2E_HOST=http://localhost:5181 STUDIO_E2E_BOOTSTRAP_CODE=<code> npx playwright test --project=host passkey
```

Its first run found that the client sent the browser's credential without `clientExtensionResults`, the authenticator's attachment and its transports, which WebAuthn's JSON form carries and the host's handler requires: every real authenticator's attestation was refused, while the stand-ins, which wrote those fields themselves, passed. `credentialJson` in `lib/webauthn.ts` now writes them from the credential's methods (`webauthn.test.ts`), and the account page shows the recovery codes the host returns with a first passkey, as it does for the authenticator app (`Account.test.tsx`).

Vitest fails a run on an unhandled error, with one exception: undici's `assert(!this.aborted)` under MSW's socket interceptor, a race of those two libraries when a test leaves a screen, is ignored by its message and stack (`onUnhandledError` in `vite.config.ts`).
