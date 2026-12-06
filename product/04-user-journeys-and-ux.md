# 04 — User Journeys and UX

Journeys describe the intended experience end to end and name the requirements they exercise. Each journey is automated as an end-to-end test (see `design/10-test-strategy-and-quality-gates.md`).

## 1. Journeys

### J1 — First cited answer in fifteen minutes (Omar, Kira) · R1

| Step | User does | System does | Requirements |
|---|---|---|---|
| 1 | Starts the minimal profile with one command | Applies the schema, starts the application, prints the bootstrap link | NFR-PORT-002, FR-ADM-011 |
| 2 | Opens the link, creates the administrator account | Creates the account and personal workspace | FR-ID-006, FR-ID-010 |
| 3 | Adds a model provider instance and picks default chat and embedding models | Verifies the connection, lists models | FR-MOD-003…009 |
| 4 | Creates a dataset and drops in five files | Uploads with progress, queues ingestion, shows live stage and percentage | FR-DS-001, FR-ING-001…010 |
| 5 | Opens a document | Shows chunks beside the source | FR-CHK-001…002 |
| 6 | Opens retrieval testing and tries a query | Shows ranked chunks with scores and highlights | FR-RET-020 |
| 7 | Creates a chat assistant on the dataset and asks a question | Streams a grounded answer with citations; hovering a citation shows the passage; clicking opens the source page | FR-CHAT-001…010 |

**Success:** steps 1–7 complete in 15 minutes by a first-time user following the quick start.

### J2 — Fixing a hard document (Kira) · R2

1. A scanned, two-column report retrieves badly. Kira opens the parsed view and sees garbled reading order. *(FR-CHK-007)*
2. She switches the dataset's PDF parsing to layout-aware with multi-column recognition and header/footer removal, and re-parses the document. Search keeps returning the old version until the new one is ready. *(FR-PARSE-010…012, FR-ING-005)*
3. The chunk viewer now highlights tables and paragraphs correctly. She merges two chunks' meaning by editing one, disables a boilerplate chunk, and adds keywords to a key table. *(FR-CHK-002…005)*
4. She enables auto-questions and contextual summary for the dataset and applies the change to all documents. *(FR-ENR-002, FR-ENR-004, FR-DS-007)*
5. She saves five test questions with expected documents and runs the evaluation; recall@10 rises from 0.6 to 0.9. *(FR-RET-022)*

### J3 — Building a support agent (Ben) · R3

1. Ben picks the *Customer support* template. *(FR-AGT-002)*
2. He edits the Begin greeting, points the Retrieval node at the product-manual dataset, and adds a Categorize node routing *product question*, *order status* and *other*. *(FR-AGT-010, 012, 016)*
3. For *order status* he adds an HTTP request node calling the order API with a stored credential, and an Agent node that phrases the result. *(FR-AGT-021, 011, FR-TOOL-004)*
4. He runs a test; the trace shows each node's inputs, outputs and timing. One branch fails; he debugs that node alone with sample input. *(FR-AGT-040…041)*
5. He publishes version 1, copies the embed snippet into the help-centre page and connects a Teams channel. *(FR-AGT-004, 053, FR-CH-001)*
6. A week later he edits the draft; production keeps running version 1 until he publishes version 2. *(FR-AGT-004)*

### J4 — Embedding answers in a product (Dana) · R1–R3

1. Dana creates an API key scoped to one assistant. *(FR-ID-030)*
2. She points the OpenAI client library at `/openai/v1` with `model: "assistant/{id}"` and streams an answer; citations arrive in the documented extension field. *(FR-API-010)*
3. She uploads documents and polls ingestion through the .NET client. *(FR-API-031, FR-API-006)*
4. She writes a custom tool plugin from the SDK template, runs the conformance kit locally, and deploys it; the tool appears in the catalogue. *(FR-EXT-004, FR-TOOL-001)*
5. She registers an outbound webhook for *document failed* events. *(FR-API-040)*

### J5 — Keeping knowledge current (Kira, Priya) · R4

1. Priya adds a SharePoint data source with an OAuth sign-in and tests it. *(FR-CON-002)*
2. Kira links a site library to a dataset on a 30-minute schedule. The first sync loads everything; later syncs pick up only changes; a deleted page disappears from answers after the next prune. *(FR-CON-003…005)*
3. A sync fails on an expired token; the log shows the reason; Priya re-authorises and resumes it. *(FR-CON-006…007)*
4. Citations in answers link back to the SharePoint page. *(FR-CON-009)*

### J6 — A question that needs investigation (Eli) · R4

1. Eli asks "How did the warranty terms change between the 2023 and 2025 contracts?" in **Agentic** mode at *Medium* effort. *(FR-CHAT-011, FR-RET-051)*
2. Progress lines appear: searching, reading the 2023 contract, reading the 2025 contract. *(FR-RET-053)*
3. The answer compares both, citing clauses from each document; a statement the corpus cannot support is called out as not found. *(FR-RET-054)*

### J7 — Operating the platform (Omar) · R3

1. Omar deploys the scale profile from the manifests that ship with the product, with separate ingestion and run workers. *(NFR-PORT-004…005)*
2. The admin console shows hosts, queue depths and dependency health; an alert fires on queue age. *(FR-ADM-002, NFR-OBS-007)*
3. He raises ingestion concurrency at runtime, sets workspace quotas and reviews usage. *(FR-ADM-003, 006, 007)*
4. He upgrades: runs the migration step, then rolls the hosts; suspended agent runs resume afterwards. *(FR-ADM-011, NFR-AVAIL-004, NFR-COMP-003)*
5. He performs a restore drill from backup. *(FR-ADM-010)*

### J8 — Proving isolation (Sam) · R3

1. Sam reviews the permission matrix and the audit log of sharing changes. *(FR-ID-012, FR-ID-040, FR-ADM-008)*
2. She runs the published isolation test suite against the staging deployment; it reports zero cross-workspace access. *(NFR-SEC-001)*
3. She confirms no content appears in telemetry and that secrets are masked everywhere. *(NFR-PRIV-002, NFR-SEC-004)*

## 2. Screen inventory

| Area | Screens | Release |
|---|---|---|
| **Access** | Sign in, register, forgot/reset password, accept invitation, first-run bootstrap | R1 |
| **Home** | Recent datasets, assistants and agents; getting-started checklist | R1 |
| **Datasets** | List; create; *Documents* (upload, status, bulk actions); *Chunk viewer* (source + chunks); *Parsed view*; *Retrieval testing*; *Configuration* (basic, parsing mode, parser, chunker, extractor, indexer, data sources); *Metadata*; *Artifacts* (tree, mind map, graph, timeline, wiki, skills); *Logs* | R1 (list, documents, configuration basic, testing) · R2 (viewer, full configuration, metadata, logs) · R4 (artifacts) |
| **Files** | Folder browser, upload, preview, link to datasets, skill spaces | R2 |
| **Chat** | Assistant list; chat workspace (conversations, message box with mode, web-search and attachment controls, citations panel, source viewer); assistant settings; multi-model comparison; embed dialog | R1 (core) · R3 (embed) · R4 (agentic, comparison) |
| **Search** | Search app list; search page (results, summary, related, mind map); settings; share | R4 |
| **Agents** | List with tags; template gallery; canvas editor (node palette, configuration panel, variable picker, checklist, run/trace panel, version history); run history; webhook settings and logs; embed dialog | R3 |
| **Pipelines** | Pipeline list; pipeline canvas; test run and stage inspector; compilation template groups and editor | R3 (pipelines) · R4 (compilation) |
| **Memory** | List; messages and items; configuration | R4 |
| **Data sources** | Catalogue; data source detail (configuration, links, sync logs) | R4 |
| **Channels** | Channel list; channel configuration and runtime status | R4 |
| **Workspace settings** | Profile; members and invitations; model providers and default models; API keys; MCP servers; tool credentials; usage; language and theme | R1 (profile, providers, keys) · R3 (rest) |
| **Admin console** | Users; workspaces; system status; runtime settings; plugins; sandbox; quotas; audit log | R3 |
| **Public** | Shared chat page, shared agent page, shared search page, embeddable widgets | R3–R4 |

## 3. UX rules

1. **Show the evidence.** Wherever a chunk appears (retrieval testing, citations, search results), its source is one click away at the exact page and region.
2. **Streaming is the default.** Any model output streams; reasoning is visually separate and collapsed by default; a stop control is always visible while streaming.
3. **Nothing blocks on background work.** Uploads, ingestion, compilation and sync show progress and let the user keep working; completion and failure raise in-app notifications.
4. **Configuration explains itself.** Every setting shows its default, its effect and, where relevant, its cost ("adds one model call per chunk").
5. **Safe by default.** Destructive actions confirm and state what will be removed; re-parse warns about manual chunk edits; publishing shows a diff from the previous version.
6. **Draft versus published is always visible** on agents and pipelines, with the published version number.
7. **Unavailable is explained, not hidden**, when the cause is fixable configuration (for example a Code node without a sandbox). Options that the deployment cannot offer are hidden.
8. **Keyboard first on the canvas and in chat**: documented shortcuts for add node, connect, delete, undo/redo, run, send, stop, new conversation.
9. **Consistent sharing control**: the same Private/Workspace control and wording on every shareable resource.
10. **Errors are actionable**: message, cause when known, next step, and a trace id for support.

## 4. Embeddable widgets

A widget is a script tag plus a container element, or an iframe. It supports: theme tokens (colours, radius, font), locale, initial input values, welcome message, attachment upload where the assistant allows it, citations with source preview, and an allowed-origin list. It authenticates only with an embed token (FR-ID-031).
