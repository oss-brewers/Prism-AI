# 12 — User Interface

The specification of Studio's web client: who uses it and for what, how it is organised and laid out, the patterns and controls it is built from, each screen, and the qualities it must have. [L10](../low-level-design/L10-web-client.md) is its low-level design; [the implementation plan's phase T13](../implementation/15-phase-t13-web-client.md) builds it.

**Owner's decision, 2026-12-25.** Studio's web client is written for Studio, in React and TypeScript, to this specification. It is not Prism-RAG's client moved: the parts of [design 08](08-api-and-web-client.md), section 3, of L10, and of STU-ORG-1 that said so are replaced by this document. The client still uses only Studio's documented API (STU-API-1), and the canvas keeps the behaviour that design 03 and L03 specify.

## 1. Principles

Each principle is a rule a screen is reviewed against. A screen that breaks one is a defect, whatever its looks.

| # | Principle | What it means in Studio |
|---|---|---|
| P1 | Show where things stand | Every object that changes on its own says its state, always in the same place: a draft's save state, a run's status, a workspace's provisioning, a setting "not yet in effect", a live version. A wait longer than a second shows progress; one longer than ten says what it is waiting for |
| P2 | Recognise, don't recall | People choose; they do not type identifiers. Pickers offer what fits, with the reason beside what does not; recent and pinned items come first; the command palette finds any object or action by name |
| P3 | Disclose progressively | The first screen of a task asks for what most people need and nothing else. Advanced settings are one click away, collapsed, with their current value summarised. Templates start a design; a blank canvas is the second choice |
| P4 | One pattern for one job | A list opens a detail; a detail edits in place or in a side panel; a destructive action is confirmed the same way everywhere. The same words name the same thing on every screen (section 10) |
| P5 | Prevent errors, then make them cheap | Validate as people type, with the server's rules; disable what cannot be done and say why; make edits undoable; confirm only what cannot be undone, and then by naming what will be lost |
| P6 | Say what happened and what to do | Every error names what failed in plain words and offers the next step: retry, fix this field, ask an administrator, wait 20 seconds. A trace identifier can be copied, never shown first (STU-UX-5) |
| P7 | People stay in control | A run can be cancelled; a long operation can be left and come back to; nothing is published, set live, deleted or spent without a person's act. The client never acts on what a model or a document says (STU-GOV-5) |
| P8 | Fast for experts, clear for newcomers | Every action has a keyboard path and the frequent ones a shortcut; lists keep their filters; bulk actions where people act on many. Nothing that speeds an expert hides a step a newcomer needs |
| P9 | Calm and dense where it helps | No decoration that carries no meaning. Data screens are compact; reading screens (chat, documents) are generous. Colour is never the only signal |
| P10 | Trust is visible | What an agent may do is shown where it is built and where it runs: a tool's risk, whether a call waits for approval, what the policy withholds, what a run cost |
| P11 | Accessible by construction | WCAG 2.2 AA (STU-UX-3) is a property of the components, not a pass at the end: every control is reachable by keyboard, named for a screen reader, and visible at 400 % zoom |
| P12 | Quick | The budgets of section 12 are tested on every build |

## 2. People and their jobs

| Person | Role in a workspace | Comes to Studio to | Measure of success |
|---|---|---|---|
| Builder | `builder` | Design agents, teams, flows and context layers; test them; publish them as apps | STU-UX-1: from an empty workspace with a model connection, a chat app over an agent with one tool in 10 minutes without documentation; STU-UX-2 in 15 with a context layer |
| Administrator | `admin`, `owner` | Connect models, register tools and MCP servers, set the policy, manage members, keys and secrets, read usage and the audit trail | A policy change shows where it is not yet in effect; no secret is ever shown back |
| Decider | any member assigned | Approve or reject a tool call, answer a question a run asks | An item is decided in one screen with what it needs to judge, including from a phone |
| App user | a member, or a visitor of a shared or embedded app | Talk to an app, upload a document, follow citations | The answer streams; an approval or question asked of them appears inline |
| Developer | an administrator's key | Call an app over the API | A key is made, copied once and used in under a minute; the request is shown as code |
| Operator | `is_operator` | Look after the deployment: workspaces, the deployment's policy, health, usage across workspaces | Sees what is degraded before a workspace tells them |

## 3. Information architecture

![The areas of the client and how they lead to each other](images/ui-navigation.svg)

| Area | Path | Holds | Shown to |
|---|---|---|---|
| Home | `/w/{ws}` | Getting started, recent designs, what waits for me, my apps, the gallery | Every member |
| Build | `/w/{ws}/solutions` | Solutions; in each, its designs by kind, its apps and releases; each design's canvas | Builder and above |
| Apps | `/w/{ws}/apps` | Apps I may use; an app's page; the chat of a chat app | Every member; the app's settings to its builders |
| Inbox | `/w/{ws}/inbox` | Approvals and questions waiting for a person | Every member |
| Runs | `/w/{ws}/runs` | Runs of the workspace's apps, with their traces | Builder and above (a viewer sees the runs they started) |
| Catalogue | `/w/{ws}/catalogue/…` | Models and the playground, tools, MCP servers, skills, guardrails, sandboxes, prompts, secrets | Builder to read; administrator to change models, secrets, MCP servers, sandboxes and required guardrails |
| Context | `/w/{ws}/context/…` | Datasets, documents, templates, retrieval tests, memories | When the capability `context` is present |
| Operate | `/w/{ws}/operate/…` | Usage and cost, audit, evaluation, health | By permission |
| Settings | `/w/{ws}/settings/…` | The workspace, members and groups, keys and embed tokens, policy, retention | Administrator and owner |
| Admin | `/admin/…` | Workspaces, the deployment's policy, usage across workspaces | Operator |
| Account | `/me` | Profile, second factors, sessions, language and theme | Everyone signed in |
| Sign-in | `/sign-in` | Password, passkey, identity providers | Anyone |

Every screen has an address that can be bookmarked and shared, including a list's filters and a canvas's selected node (`?node=`). The browser's back button undoes navigation and never an edit. An area a person cannot use is absent from their navigation, not shown disabled; an action they cannot take on a screen they can see is shown disabled with the reason.

## 4. Layout

### 4.1 The application shell

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ ◆ Prism Studio  [acme ▾]      [ Search or run a command…  Ctrl K ]  🔔3  ?  (A) │  top bar, 48 px
├────┬─────────────────────────────────────────────────────────────────────────┤
│ ⌂  │  Solutions › Support › triage-agent                    ● Saved  [Test] [Publish]│  page header
│ ▣  ├─────────────────────────────────────────────────────────────────────────┤
│ ▶  │                                                                         │
│ ✉3 │                         content                          │ side panel  │
│ ⏱  │                                                          │ (optional)  │
│ ☰  │                                                          │             │
│ ⚙  │                                                                         │
└────┴─────────────────────────────────────────────────────────────────────────┘
  nav rail: 56 px collapsed, 240 px expanded
```

| Part | Content | Behaviour |
|---|---|---|
| Top bar | The product mark; the workspace switcher (name, state, a search over the person's workspaces); the command palette's field; the inbox's count; help; the account menu | Fixed. The workspace switcher shows a workspace that is provisioning, suspended or deleting with its state |
| Navigation rail | The areas of section 3, icon and label, in the order of the table; Settings and Admin at the foot | Expanded at 1280 px and wider, collapsed to icons below, a drawer below 768 px. The person's choice is kept. The current area is marked by shape and colour |
| Page header | A breadcrumb, the page's title, its state badge, its primary action and an overflow menu of the rest | One primary action at most. The title is the page's `h1` |
| Content | The page | Scrolls on its own; the shell does not |
| Side panel | The detail of a selected row, or a form for a quick edit | Resizable, 360–720 px, closed with Escape; a link to its full page. Below 1024 px it covers the content |
| Banner | A degraded component, a suspended workspace, an expiring session | Under the top bar, dismissible unless it blocks work |
| Toasts | The outcome of an action that finished out of sight | Bottom right; one at a time with a queue; an Undo where the action can be undone |

### 4.2 Breakpoints

| Width | Layout | What works |
|---|---|---|
| ≥ 1440 px | Rail expanded, side panel beside the content | Everything |
| 1024–1439 px | Rail expanded or collapsed; side panel beside | Everything |
| 768–1023 px | Rail collapsed; side panel over the content | Everything but the canvas, which is read-only below 1024 px with a notice |
| < 768 px | Rail as a drawer; one column | Home, Apps and chat, Inbox, Runs, Account. Other areas say that they need a wider screen and link to the same page |

### 4.3 Grid, spacing and density

A 4 px base; spacing in steps of 4, 8, 12, 16, 24, 32, 48. Content width is fluid with a reading measure of 72 characters for prose. Two densities: comfortable (default) and compact (rows of 32 px instead of 40), chosen in the account and remembered.

## 5. Patterns and controls

Every control is a Fluent UI 9 component or one composed from them (L10, section 4). The patterns below are the only ones used for their job.

### 5.1 Lists

| Element | Rule |
|---|---|
| The grid | Columns with a header that sorts; the first column is the object's name and links to it; state as a badge with an icon and a word; times relative with the absolute time on hover; numbers right-aligned with units |
| Filters | A search field and filter chips above the grid; the active filters in the address; "Clear filters" when any is set |
| Paging | Cursor pages loaded as the person scrolls, with a count where the API gives one |
| Selection | A check column when a bulk action exists; the bulk bar replaces the filter bar while rows are selected |
| Row actions | An overflow menu at the row's end, and the same actions in the side panel |
| Empty | Says what the list is for and offers the action that fills it ("Connect a model"), never a bare "No data" |
| Loading | Skeleton rows the height of real rows, after 150 ms; never a spinner over an empty page |
| Failed | The error's sentence, Retry, and the trace identifier behind "Details" |

### 5.2 Details and editing

A detail is a page with tabs when the object has several parts (an app: Overview, Runs, Sessions, Access, Settings), and a side panel when it has one. Editing is in place for one field (a name), in a side panel for a group of fields, and on its own page for a large object (a policy). Saving is explicit for forms (a primary button, enabled when the form is dirty and valid) and automatic for drafts on the canvas, whose state the header shows.

### 5.3 Forms

| Rule | Detail |
|---|---|
| Labels | Above the field, in sentence case, with "(optional)" for an optional field rather than an asterisk for a required one |
| Help | A short line under the field; longer help behind an information button |
| Validation | On blur and on submit, never on each key until the field has been left once; the server's field errors (`errors[]` of a problem) placed on their fields; a summary at the top of a long form, each item a link to its field |
| Defaults | Every field that can have a sensible default has it |
| Leaving | A dirty form asks before navigation; a draft on the canvas does not, because it saves |
| Actions | At the foot, right-aligned: the primary action last; Cancel beside it |
| Secret fields | Write-only: empty when shown, "Set" or "Replace" as their label, the value never in the client's state after the request (L10, section 11) |

### 5.4 Confirmations and dialogs

A dialog is used to confirm an act that cannot be undone or that costs, and to show a value once. Deleting a workspace asks the person to type its name; revoking a key or deleting a secret names what will stop working; setting a version live shows what changes and who will see it. Everything else is undoable and is not confirmed: a toast offers Undo instead. A new key or embed token is shown once in a dialog with a copy button and the sentence "You will not see it again"; the dialog closes only when the person says they have copied it.

### 5.5 Feedback and status

| Situation | Treatment |
|---|---|
| A state of an object | A badge: icon, word, and a colour from the status palette (neutral, informative, success, warning, danger). The same state has the same badge everywhere |
| An action under a second | The control's own pressed state; no spinner |
| An action over a second | The control shows progress and the rest of the page stays usable |
| An operation of minutes (a deletion, a provisioning) | An operation card with its steps and their outcomes, followed live, which can be left and found again from the object |
| Success out of sight | A toast |
| A setting not yet in effect | A warning badge beside the setting, "Not yet in effect in Prism-Agents", with the reason and a retry for an administrator |
| A degraded component | A banner naming the component and what is affected |
| A rate limit | The message with a countdown from `Retry-After`; the action re-enabled when it ends |

### 5.6 Navigation aids

| Aid | Behaviour |
|---|---|
| Command palette | `Ctrl K` (`⌘ K`): searches objects (solutions, designs, apps, runs, catalogue items, settings) and actions ("New agent", "Connect a model", "Switch workspace"), each with its shortcut. Recent items first. It is the same list of actions the screens offer, filtered by permission |
| Shortcuts | `?` lists them for the current screen. Global: `G` then `H`, `B`, `A`, `I`, `R`, `C` for an area; `/` focuses search; `N` creates on a list. Canvas: section 6.4 |
| Breadcrumbs | On every page below an area's first level; each crumb a link |
| Back to where I was | Leaving and returning to a list restores its filters, sort and scroll |

### 5.7 Direct manipulation

People act on objects where they see them. Every drag has a pointer alternative that needs no drag and a keyboard path (WCAG 2.2, 2.5.7), and every manipulation can be undone.

| Interaction | Where | Behaviour | Without dragging |
|---|---|---|---|
| Drag from the palette | Canvas | A node follows the pointer as a ghost card; valid drop places are lit, an invalid one shows why; dropping on an edge inserts the node into it | Enter on a palette item adds it at the focused place; "Insert after" on a node's menu |
| Drag to connect | Canvas | From a port, a line follows the pointer; compatible ports enlarge and glow, incompatible ones dim with the reason on hover; release on a node connects to its first fitting port | `C` on a node, then choose the target from a searchable list |
| Drag an attachment onto an agent | Agent canvas | A tool, skill, guardrail or context layer dragged from the palette or the catalogue snaps to its side of the agent node | "Add tool…" on the agent node's menu |
| Move and arrange | Canvas | Drag one node or a marquee selection; alignment guides and an 8 px snap; Shift constrains to an axis; Alt-drag duplicates | Shift+arrows move by 8 px, Ctrl+Shift+arrows by 1 px; "Tidy" arranges all |
| Reorder | Model routes' fallbacks, a switch node's cases, structured-output fields, policy list entries, pinned apps, columns of a grid | A drag handle on hover; the list opens a gap where the item will land; the new order is saved at once with Undo | Move up / Move down in the item's menu; Alt+↑ / Alt+↓ |
| Drop files | Chat composer, a dataset, skill import, tool import, policy import, canvas | A drop zone appears only while files are dragged over the window, naming what will happen ("Drop to import 3 operations from orders.yaml"); a wrong type is refused before release | A Browse button beside every drop zone |
| Drop or paste JSON | Canvas | A pasted or dropped design document or set of nodes is added as a selection, references among them rewritten | Paste (Ctrl V) |
| Not by drag | Decisions in the inbox, setting a version live, deleting | Deliberately not offered: an act with consequences is never a drag, which is too easy to make by mistake (P5) | The explicit buttons of their screens |
| Resize | Side panel, palette, bottom drawer, grid columns | Drag the divider; double-click resets; sizes remembered per person | Keyboard on the focused divider: arrows resize |

### 5.8 Other modern patterns

| Pattern | Use |
|---|---|
| Inline editing | Names and descriptions edited where they are shown: click or Enter, Enter saves, Escape cancels |
| Optimistic updates | Toggles, renames, reorders and decisions show their result at once and roll back with a message if the server refuses |
| Undo instead of confirm | Deleting a draft node, a catalogue item that nothing uses, or an invitation is done at once with Undo in a toast for ten seconds (P5) |
| Context menus | Right-click (or Shift+F10, or the overflow button) on a node, a row or a card offers the object's actions; the same actions as its menu |
| Multi-select | Ctrl/⌘-click and Shift-click in grids and on the canvas; a marquee on the canvas; the bulk bar or the panel acts on all |
| Hover cards | A reference to a person, an app, a version or a run shows a summary card on hover or focus after 500 ms |
| Autosave | Drafts save themselves (6.4); a form never loses what was typed if the page reloads (kept in session storage until submitted) |
| Assistance inline | Drafting and improving a prompt, suggesting a design from a description, explaining a finding: a suggestion shown beside the field, accepted, edited or discarded; never applied unasked (P7) |
| Live updates | Lists and details that others change (inbox, runs, provisioning) update in place, with a subtle highlight, and never move a row under the pointer |
| Onboarding | The getting-started checklist and, on first opening of the canvas, a three-step tour that can be skipped and replayed from Help |
| Smart empty canvas | A new design offers its kind's templates and a starting node, not a blank grid |

## 6. Screens

Each screen lists its purpose, its parts, the API it uses (L09; routes marked † exist after the work package that builds them, and are answered by the client's mock server until then), its actions and its own states beyond those of section 5.

### 6.1 Sign-in and choosing a workspace

| | |
|---|---|
| Purpose | Prove who one is and reach a workspace |
| Parts | Password with "Show"; passkey; one button for each identity provider the deployment trusts; a second-factor step when required; "Forgot password". Then: the person's workspaces as a list with their roles and states, and "Create workspace" |
| API | `/auth/*`†, `/me`†, `GET /workspaces`† |
| Rules | The same error for an unknown account and a wrong password; a delay shown after repeated failures (L08, section 1.1); a return address kept through sign-in. In single tenancy mode the step is skipped and the one workspace opens |

### 6.2 Home

| Part | Content |
|---|---|
| Getting started | For a new workspace: a checklist of three steps (connect a model, create an agent from a template, publish it as an app) whose items tick themselves from the workspace's state, and which can be dismissed |
| Waiting for me | The first five inbox items assigned to me, each decidable from here |
| Recent | The designs and apps I opened, as cards with their kind, state and last change |
| My apps | The apps I use most |
| Gallery | Templates by kind (support agent, research team, document Q&A, approval flow), each with "Use template". A template is a solution package, shown by its entry design's kind and document (L01, section 8); `GET /gallery?kind=` filters by kind |

### 6.3 Solutions and designs

| Screen | Content | Actions |
|---|---|---|
| Solutions | A grid of cards (name, description, counts of designs by kind, last change) with a list view | New solution, From template, Import |
| A solution | Tabs: Designs (grouped by kind, each with its state: draft, published version n, live in n apps), Apps, Releases, Settings. No route lists a solution's releases, so the Releases tab explains what a release is and offers Publish several | New design of a kind, Publish several (a release), Export |
| A design | Opens its canvas (6.4). Versions and their differences are a panel of the canvas | — |

API: `/solutions`†, `…/designs`†, `…/draft`†, `…/versions`†, `/gallery`†.

### 6.4 The canvas editor

The editor is the one screen built for the pointer and the keyboard together, at 1024 px and wider.

```
┌─────────────────────────────────────────────────────────────────────────────────┐
│ ← triage-agent  Agent  ● Saved   ↶ ↷  ⌕   [Checklist 2]  [▶ Test]  [Publish ▾]     │ toolbar
├────────────┬───────────────────────────────────────────────────┬────────────────┤
│ Palette    │                                                   │ Panel          │
│ ⌕ search   │            ┌────────┐                              │ Lookup order   │
│ ▸ Models   │   [Docs]───│ Agent  │───[Lookup order] ⚠Destructive │ ─────────────  │
│ ▸ Tools    │            └────────┘                              │ Name           │
│ ▸ Context  │               │                                    │ Risk  ▾        │
│ ▸ Guards   │           [PII mask]                    ┌──────┐   │ Approval ○ ●   │
│            │                                         │ mini │   │ Advanced ▸     │
│            │   − 100 % +  ⤢ Tidy                      └──────┘   │                │
├────────────┴───────────────────────────────────────────────────┴────────────────┤
│ Checklist · Test chat · Run · Versions                                    ⌃ hide │ bottom drawer
└─────────────────────────────────────────────────────────────────────────────────┘
```

| Part | Behaviour |
|---|---|
| Toolbar | Back to the solution; the design's name (renamed in place) and kind; the save state (`Saved`, `Saving…`, `Unsaved changes`, `Offline — kept on this device`, `Conflict`); undo and redo; search on the canvas; the checklist's count of errors and warnings; Test; Publish, with "Publish and set live" in its menu |
| Palette | The catalogue's node types for this kind, grouped and searched (STU-CNV-3), with recently used types first. An entry that cannot be used says why on hover: the policy withholds it, a capability is missing, the kind allows one and it is placed. Dragged to the canvas (onto empty space, onto an edge to insert, onto an agent to attach), or added with Enter at the focused position (section 5.7) |
| Canvas | Nodes as cards with an icon, a name, a summary of their key setting, their ports, and badges: an error or warning, a tool's risk, "waits for approval", an estimated cost (STU-CNV-8). Direct manipulation throughout (section 5.7): drag to place, drag from a port to connect, marquee and Shift-click to select, alignment guides and snapping, Alt-drag to duplicate, right-click for a node's actions, double-click to rename. Zoom with the wheel or pinch, pan with Space-drag or the middle button, fit, a minimap, and "Tidy" (automatic layout). A selected node's connections are highlighted. Dropping a design's JSON or a set of copied nodes adds them |
| Panel | The selected node's settings, generated from its schema (STU-CNV-1), with the editors of L10, section 6: template text with reference chips, the reference picker (STU-CNV-5), the rule builder (STU-CNV-9), the model picker with prices, secrets write-only. Advanced fields collapsed. The node's findings at the top of the panel |
| Bottom drawer | Checklist: every finding, grouped by node, each selecting its node and field when chosen (STU-CNV-4). Test chat: a conversation with the draft; for a flow, a form of its inputs. Run: the last test run's timeline. Versions: the published versions, a difference against the draft by node, and Restore |
| Kind-specific | Agent: the agent node in the centre with attachments on their sides (tools right, context left, guardrails above, skills and sandbox below); its instructions open in a wide editor with a try pane. Team: the pattern chosen first, which decides what a connection means; the tree's budget shown as one bar. Flow: a free graph with an error branch on each node, single-node runs, and the run overlay. Context: two lanes, ingestion and retrieval, with a pinned sample document and a pinned question |
| Test and overlay | A test runs the saved draft; the canvas shows the path taken, the node running, and each node's time and cost; a node's input and output open in the panel. The draft is read-only while its test runs |
| Publish | A dialog: the checklist's verdict (Publish is enabled only with no error, STU-CNV-4), the policy's findings with their rules, a note for the version, and "Set live in" with the apps that use the design. The outcome shows the version and links to its apps |
| Locks | A draft another person is editing opens read-only with their name and avatar, and follows their saves live |

Keyboard (STU-CNV-7): Tab moves through toolbar, palette, canvas and panel; on the canvas, arrow keys move between nodes in reading order, Shift+arrows move the focused node, Enter opens its panel, `C` starts a connection from its first free port and offers the targets as a searchable list, Delete removes, `Ctrl Z` and `Ctrl Shift Z` undo and redo, `Ctrl C` and `Ctrl V` copy and paste, `Ctrl F` searches, `0` fits, `T` tests. Every change is announced ("Added Lookup order, connected to Agent").

### 6.5 Apps

| Screen | Content | Actions |
|---|---|---|
| Apps | A grid of the apps I may use: name, kind, live version, access, last run | New app (builder), Open |
| An app | Tabs. Overview: what it runs (the design and its live version), its kind and access, how to reach it (link, embed snippet, API example with a key placeholder), a sparkline of runs and cost. Runs: its runs. Sessions: conversations (chat apps). Access: who may use it, keys, embed tokens with their origins. Settings: name, cancel-on-leave, limits | Set live (a version picker with its difference and history), Disable, Copy link, Make embed token |
| Chat | Section 6.6 | — |

API: `/apps`†, `/apps/{app}/live`†, `POST /apps/{app}/runs`, `/runs/{run}`, `/embed-tokens`, `/keys`.

### 6.6 Chat

| Part | Behaviour |
|---|---|
| Layout | Conversations on the left (collapsible), the conversation in the centre with a reading width of 72 characters, sources on the right when an answer cites any |
| Composer | Multi-line, Enter sends and Shift+Enter breaks a line; attachments by dropping files anywhere on the conversation, pasting an image, or a button, where the app allows, each shown as a chip with its upload progress; Stop while an answer streams; ↑ in an empty composer edits the last message |
| Answer | Streams as it is written, rendered as sanitised Markdown with code highlighted and copyable (STU-SEC-6); citations as numbered chips that open the source at its passage; feedback (helpful or not, with a comment) |
| Waiting on me | An approval the run needs from this person, or a question it asks, appears inline as a card with its choices; one asked of someone else shows "Waiting for approval by Finance" |
| Errors | A failed answer says why and offers Retry; a refused request (limit, policy) says so in words and with when to try again |
| Embedded | The same conversation in a separate page for a site, with the site's colours, without the shell, and with nothing of the workspace beyond the app |

### 6.7 Inbox

A split view: the list on the left (assigned to me, to my groups, all I may see; filter by app and kind), the selected item on the right.

| Item | Shows | Actions |
|---|---|---|
| Tool approval | The app and run, the tool with its risk, its arguments as a readable table (and raw JSON behind a toggle), why it waits (the rule), who else may decide, when it expires | Approve, Reject (a reason asked), Approve with changes (the arguments editable as a form from the tool's schema) |
| Question | The question and the form of its answer | Answer |
| Decided | Who decided what and when; read-only | — |

Bulk approve and reject for items of the same tool. Keyboard: `J` and `K` move, `A` approves, `R` rejects. A second decision by someone else meanwhile is shown as "Already decided by …" rather than an error.

### 6.8 Runs

| Screen | Content |
|---|---|
| Runs | A grid: app, design and version, started by, status, duration, cost (an unknown cost shown as "—", never as zero), started at. Filters: app, status, mode (live, test), time |
| A run | Header: status, app, version, who started it, cost and tokens; Cancel, Suspend or Resume as its state allows. Tabs. Timeline: the events in order with their times. Trace: the tree of steps (model calls, tool calls, child runs) with inputs and outputs per step. Conversation: for a chat run. For a flow: its canvas with the overlay, read-only, of the version it ran |

### 6.9 Catalogue

| Screen | Content and actions |
|---|---|
| Models | Connections (provider, endpoint, credential set or not, Check), defaults by kind, routes with fallbacks, quotas with their use; prices read-only. The settings' version guards a concurrent edit |
| Playground | One prompt to up to four models side by side, each streaming with tokens, cost and time |
| Tools | The list with risk and whether a call waits for approval under the policy; a tool's page with its descriptor, source settings, credential and Test; Import from OpenAPI (pick operations); a tool from one HTTP request with placeholders |
| MCP servers | A server's tools with their risks; Refresh; a changed list shown as a difference to Accept |
| Skills | Import a folder or archive; a file tree; versions and their difference |
| Guardrails | Choices: guardrail type, stage, settings, what a finding does; "Required of every agent" for an administrator |
| Sandboxes | Profiles: isolation, limits, destinations; "Within policy" or "Outside policy: rule"; a try pane that runs code and shows output, time and exit code (absent where the runtime is not in process) |
| Prompts | Versions with a difference; variables declared; Draft and Improve, which show a suggestion to accept, edit or discard — nothing is saved until accepted |
| Secrets | Names, kinds and when set; Set and Replace as write-only fields; Delete names the credentials that use the secret |

### 6.10 Context

Present only with the capability `context`: datasets and their documents with ingestion progress, templates, a retrieval test that shows the strategy's trace, memories. Its screens call Prism-RAG's API through Studio's forwarding (design 05, section 3.4) and follow this document's patterns.

### 6.11 Operate

| Screen | Content |
|---|---|
| Usage | Cost and tokens over time, by model, app and person, as charts with a table beneath; a period picker; export. Unknown prices are counted and shown apart |
| Audit | The workspace's records: who, what, on what, when, with details; filters by action and person; Export and Verify the chain |
| Evaluation | Sets, runs and comparisons (T11.5) |
| Health | Each component: reachable, version, supported; what a degraded component affects |

### 6.12 Settings

| Screen | Content and actions |
|---|---|
| Workspace | Name; state and provisioning by component, with "not yet in effect" items and Retry; Delete workspace (owner): a dialog that names everything that goes, asks for the workspace's name, and then follows the deletion as an operation |
| Members and groups | Members with their roles, invitations, identity provider groups mapped to roles |
| Keys and embed tokens | Keys: name, prefix, scope, last used, stale after 90 days, expiry; Make (shown once), Revoke. Embed tokens: app, origins; Make, Revoke |
| Policy | A form by section (models, tools, sandboxes, limits, approvals, context, publishing, content). Each field shows the deployment's bound beside it, and a value beyond it cannot be chosen; the policy in force (combined) is shown as a read-only column; each component's state ("In effect", "Not yet in effect: reason"); a history of versions with their differences; Save, with the apps a change would affect listed first (`POST /policy:preview`†) |
| Retention | How long runs, sessions and transcripts are kept |

### 6.13 Admin

For an operator: workspaces with their states and owners (suspend, resume, delete), the deployment's policy (read-only: it is configuration), usage across workspaces, health.

### 6.14 Account

Name and picture, language, theme (light, dark, high contrast, follow the system), density; second factors and passkeys; active sessions with "Sign out everywhere".

## 7. States

Every screen designs these states, and each has a test of its own (L10, section 12).

| State | Treatment |
|---|---|
| First use | An explanation of the area and the one action that starts it |
| Loading | Skeletons after 150 ms; content as soon as it arrives, never all-or-nothing for independent parts |
| Partial | A part that failed shows its error in place; the rest of the page works |
| Empty after filtering | "Nothing matches these filters" and Clear filters |
| No permission | The area is absent; an action is disabled with "Only an administrator can …" |
| Offline | A banner; the canvas keeps edits on the device and saves when back (L10, section 5) |
| Conflict | The canvas's conflict panel: mine, theirs, or node by node |
| Stale | A detail that changed elsewhere offers to reload, and never overwrites silently |

## 8. Errors in words

The client maps Studio's problem codes (L09, section 6) to sentences and actions; a code it does not know falls back to the problem's `detail` and the trace identifier.

| Code | What the person reads | Next step offered |
|---|---|---|
| `studio.auth.required` | Your session has ended | Sign in again, returning to this page |
| `studio.auth.forbidden` | You don't have permission to do this | Who can (the role named) |
| `studio.validation` | The fields at fault, each with its message | Focus the first field |
| `studio.policy.exceeds_deployment` | This goes beyond what the deployment allows: {rule} | The field, with the bound |
| `studio.policy.version_changed` | Someone else changed the policy while you were editing | Review their changes, then save again |
| `studio.catalogue.outside_policy` | This is outside the workspace's policy: {rule} | Open the policy (administrator) |
| `studio.design.draft_changed` | This draft changed elsewhere | The conflict panel |
| `studio.rate_limited` | Too many requests — try again in {n} seconds | A countdown, then the action re-enabled |
| `studio.plane.unavailable` | {Component} isn't answering. Your work is safe | Retry |
| `studio.workspace.not_active` | This workspace is {state} | What the state means |
| `studio.app.disabled`, `studio.app.not_live` | This app isn't available right now | Its builder's name |
| `studio.inbox.already_decided` | {Person} already decided this | Show the decision |
| `studio.internal` | Something went wrong on our side | Retry; Copy details (the trace identifier) |

## 9. Accessibility

WCAG 2.2 AA (STU-UX-3), made concrete:

| Topic | Rule |
|---|---|
| Keyboard | Every action reachable; a visible focus ring of 2 px with 3:1 contrast; no trap except a modal dialog, which returns focus to its opener; skip links to the content and to the navigation |
| Structure | One `h1` per page; landmarks for the top bar, navigation, main and side panel; tables as tables; live regions for toasts, save state and streaming answers (polite, throttled) |
| Names | Every control named; an icon-only button has a label and a tooltip; status badges carry their word, not only colour |
| Contrast | Text 4.5:1, large text and components 3:1, in every theme; the high-contrast theme follows the system's forced colours |
| Targets | 24 × 24 CSS px at least (2.5.8); 44 × 44 on touch layouts |
| Motion | Animations under 200 ms and none when the system asks for reduced motion; nothing flashes |
| Zoom and reflow | Usable at 400 % and at 320 px wide without horizontal scrolling, except the canvas and wide data grids, which scroll in their own region |
| Canvas | Nodes and edges also available as an outline (a tree of nodes and their connections) that a screen reader can navigate and edit (STU-CNV-7) |
| Time limits | None, apart from the session's, which warns two minutes ahead with "Stay signed in" |
| Authentication | No cognitive test; passkeys and password managers work (3.3.8) |

## 10. Words

| Rule | Example |
|---|---|
| Sentence case everywhere | "Connect a model", not "Connect A Model" |
| A button says what it does, with a verb | "Publish version 3", not "OK" |
| The same thing has one name | A *design* is never also a *flow* unless it is one; an *app* is never an *endpoint* |
| Plain words, British English | "Cancel run", "Organisation", "licence" |
| Numbers with units and in the person's locale | "1,240 tokens", "£0.42", "2 min 10 s" |
| No blame and no jargon in errors | "That name is taken", not "Uniqueness constraint violated" |
| Times relative near now, absolute beyond a week | "3 minutes ago", "12 Dec 2026, 14:05" |

Every text is a key of the translation catalogue (STU-UX-4). Version 1.0 ships English (United Kingdom) and the catalogue's completeness test; further languages are translations of the catalogue, not code changes.

## 11. Visual design

| Topic | Rule |
|---|---|
| Tokens | Fluent UI 9's design tokens, with Studio's brand ramp (a violet, `#5B4BDB` at its centre); no colour, size or shadow written as a literal in a component |
| Themes | Light, dark and high contrast; the system's choice by default |
| Type | The system's UI font (Segoe UI Variable on Windows, San Francisco on Apple, the platform's on others); a monospace for code and identifiers; a scale of 12, 14, 16, 20, 24, 28 |
| Icons | Fluent UI System Icons, 20 px regular and filled for the current item |
| Status palette | Neutral, informative, success, warning, danger; each a background, a foreground and a border that pass contrast in every theme |
| Elevation | Two levels: cards and panels, and overlays (menus, dialogs, toasts) |
| Motion | Panels slide in 150 ms; nothing else moves unasked |
| Kinds of design | Each kind has an icon and a hue used consistently: agent, team, flow, context layer |

## 12. Quality budgets

| Budget | Value | Tested by |
|---|---|---|
| The shell's script | 250 KB compressed or less; each area a lazy chunk of 150 KB or less | The build's bundle budget |
| First load on a mid-range laptop | Largest contentful paint under 2.5 s; interactive under 3 s | Browser tier |
| A response to input | Under 100 ms; a list's filter under 200 ms for 1,000 rows | Browser tier |
| The canvas | STU-PERF-1: 200 nodes interactive in 1.5 s; a drag at 50 frames a second at 500 nodes | Browser tier |
| Streaming | A delta on screen within one frame of its arrival; one render per frame at most | Unit and browser tiers |
| Accessibility | No violation from the automated checker on any screen | Component tier |

## 13. Engineering

React 19 and TypeScript in strict mode, built by Vite, in `products/Prism-Studio/src/Web` (L10). The client's types are generated from Studio's committed `openapi/v1.json`; a route that Studio does not serve yet is answered in development and tests by the client's mock server, which follows L09's shapes, so that the client is built end to end ahead of the server and switched to the real route by removing its mock. The host serves the built client under the role `design` with the content security policy of L10, section 11.

## 14. Traceability

| Requirement | Sections |
|---|---|
| STU-API-1 | 13; L10, sections 3 and 12 |
| STU-CNV-1, -3, -4, -5, -6, -7, -8, -9 | 6.4; L10, sections 5 to 8 |
| STU-GOV-5, STU-SEC-6 | 1 (P7), 6.6; L10, section 11 |
| STU-UX-1, STU-UX-2 | 2, 6.2, 6.4 |
| STU-UX-3 | 1 (P11), 9 |
| STU-UX-4 | 10 |
| STU-UX-5 | 1 (P6), 8 |
| STU-PERF-1 | 12 |
| STU-ORG-1 | The decision at the head of this document: the client is not moved |
