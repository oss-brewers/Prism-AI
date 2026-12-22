# 02 — Functional Requirements

Requirements are grouped by capability area. Each row has a stable identifier, the requirement, its priority (see the [README](README.md#conventions)) and the acceptance criterion that an automated test must demonstrate. Defaults are configurable unless marked fixed.

**Areas:** [Identity and workspaces](#1-identity-and-workspaces-fr-id) · [Model providers](#2-model-providers-fr-mod) · [Datasets](#3-datasets-fr-ds) · [Files](#4-file-manager-fr-file) · [Documents and ingestion](#5-documents-and-ingestion-fr-ing) · [Parsing](#6-parsing-fr-parse) · [Chunking](#7-chunking-fr-chunk) · [Enrichment](#8-enrichment-fr-enr) · [Indexing](#9-indexing-fr-idx) · [Chunk management](#10-chunk-management-fr-chk) · [Knowledge compilation](#11-knowledge-compilation-fr-kc) · [Retrieval](#12-retrieval-fr-ret) · [Chat assistants](#13-chat-assistants-fr-chat) · [Search apps](#14-search-apps-fr-srch) · [Agents and workflows](#15-agents-and-workflows-fr-agt) · [Tools and sandbox](#16-tools-mcp-and-sandbox-fr-tool) · [Memory](#17-memory-fr-mem) · [Data sources](#18-data-sources-fr-con) · [Chat channels](#19-chat-channels-fr-ch) · [APIs](#20-apis-and-developer-surface-fr-api) · [Administration](#21-administration-and-operations-fr-adm) · [Extensibility](#22-extensibility-fr-ext) · [Migration](#23-migration-toolkit-fr-mig)

---

## 1. Identity and workspaces (FR-ID)

A **workspace** is the tenancy boundary: it owns datasets, assistants, agents, memories, model configuration and usage. Every user gets a personal workspace on sign-up and may be a member of others.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-ID-001 | Users can register with email and password when self-registration is enabled, and sign in and out. | P0 | Register → sign in → session established; disabled registration returns a clear error. |
| FR-ID-002 | Passwords are stored only as salted, memory-hard hashes; credentials travel only over TLS. No reversible or custom in-transit password encryption. | P0 | Database holds no recoverable password; login over plain HTTP is refused outside development. |
| FR-ID-003 | Sign-in through external OpenID Connect providers (Microsoft Entra ID, Google, GitHub, generic OIDC). | P1 | A configured provider completes the code flow with PKCE and creates or links a user. |
| FR-ID-004 | Email verification and password reset by emailed, single-use, expiring link when SMTP is configured. | P1 | Reset link works once and expires after 60 minutes (default). |
| FR-ID-005 | Multi-factor authentication (TOTP and passkeys) per user, with single-use recovery codes; workspace owners can require it. | P2 | A workspace with MFA required blocks members without a second factor: every request in it is refused until they set one up, while their membership is kept. |
| FR-ID-006 | A first-run bootstrap creates the initial platform administrator from configuration or an interactive CLI prompt; no hard-coded default credentials. | P0 | Fresh install has no usable account until bootstrap completes. |
| FR-ID-007 | An identity provider provisions users and groups over SCIM 2.0 (RFC 7643, RFC 7644) with a provisioning token a platform administrator makes: create, update, deactivate and delete users; create groups and change their members. A group mapped to a role in workspaces gives its members that role there. | P2 | Deactivating a user at the provider ends their sessions; adding a user to a group mapped to a workspace makes them a member with the mapped role, and removing them removes that membership. |
| FR-ID-010 | Each user owns one personal workspace created at sign-up. | P0 | New user has exactly one workspace with role Owner. |
| FR-ID-011 | Owners and admins invite users by email; an invitation grants nothing until accepted; invitees can decline; members can leave; owners and admins can remove members. | P0 | Pending invitation gives no access; acceptance grants the invited role; removal revokes access immediately. |
| FR-ID-012 | Workspace roles: **Owner**, **Admin**, **Editor**, **Viewer**. Default invited role: Editor. | P1 | Role matrix in section 1.1 enforced on every endpoint. |
| FR-ID-013 | Users switch the active workspace; all lists and operations are scoped to it. | P0 | Listing datasets after switching shows only the selected workspace's resources. |
| FR-ID-020 | Shareable resources (dataset, agent, ingestion pipeline, memory, search app) have a sharing scope: **Private** (creator only) or **Workspace** (all members by role). | P0 | A Private dataset is invisible to other members; changing scope takes effect immediately. |
| FR-ID-021 | Only the resource owner or a workspace Owner/Admin can change sharing scope or delete a shared resource. | P0 | Editor receives 403 on delete and on scope change. |
| FR-ID-022 | A document's uploader keeps read, update and delete rights on that document after losing workspace access to the dataset, without gaining access to other documents. | P2 | Removed member can still fetch and delete their own upload by id only. |
| FR-ID-023 | Chat assistants and their conversations are private to their creator unless explicitly shared. | P0 | Another member cannot list or read the creator's conversations. |
| FR-ID-024 | A shareable resource can be granted explicitly, with a role (viewer, editor or admin), to a member of its workspace or to a provisioned group (FR-ID-007); a grant adds to what the sharing scope and the member's role allow and never removes it; who may change the resource's sharing scope manages its grants. | P3 | A viewer granted *editor* on a private dataset finds it, lists it and edits it; after the grant is revoked the dataset is not found; a grant to a group reaches its members who belong to the workspace and no one else. |
| FR-ID-030 | Users create, list and revoke personal **API keys** with a name, optional expiry and scopes. The full key is shown once; only a hash and a short prefix are stored. | P0 | Revoked or expired key returns 401; database holds no usable key. |
| FR-ID-031 | **Embed tokens**: signed, expiring tokens bound to exactly one published assistant, agent or search app, usable only on public embed endpoints. | P1 | An embed token for assistant A cannot call assistant B or any management endpoint. |
| FR-ID-040 | Every security-relevant action writes an audit record: actor, workspace, action, target, result, source address, timestamp. | P1 | Sign-in, key creation, sharing change, member change and deletion each produce one record. |
| FR-ID-041 | Users edit their profile: display name, avatar (≤ 4 MB), interface language, time zone, colour theme. | P0 | Changes persist and are applied on next page load. |
| FR-ID-042 | A user can delete their account; owned workspaces must be transferred or deleted first. Deletion removes or anonymises personal data. | P1 | After deletion the email can register again and no personal data remains in queries. |

### 1.1 Role matrix

| Action | Owner | Admin | Editor | Viewer |
|---|---|---|---|---|
| Use shared datasets, assistants, agents, search apps | ✔ | ✔ | ✔ | ✔ |
| Create resources; upload, parse, edit and delete documents and chunks in shared datasets | ✔ | ✔ | ✔ | — |
| Edit configuration of shared datasets, agents, pipelines, memories | ✔ | ✔ | ✔ | — |
| Delete a shared resource; change its sharing scope | ✔ | ✔ | own only | — |
| Manage model providers, default models, connectors, channels | ✔ | ✔ | — | — |
| Invite and remove members; change roles | ✔ | ✔ | — | — |
| View usage and audit log; set the workspace's retention; export the workspace | ✔ | ✔ | — | — |
| Delete or transfer the workspace | ✔ | — | — | — |

An explicit grant on one resource (FR-ID-024) gives its holder that resource's row of the matrix for the grant's role — viewer, editor or admin — in addition to what their workspace role gives. A document whose source restricts who may read it (FR-CON-011) is shown only to the users and groups its source names, to the workspace's owners and admins, and to its dataset's owner.

---

## 2. Model providers (FR-MOD)

Three levels: a **provider** (a vendor or protocol), an **instance** (credentials and endpoint for that provider), and **models** exposed by the instance. A model is addressed as `model@instance@provider`.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-MOD-001 | The catalogue of available providers comes from installed model-provider plugins, each declaring supported capabilities and a configuration schema. | P0 | Installing a plugin adds its provider to the catalogue without code changes elsewhere. |
| FR-MOD-002 | Model capabilities: **chat**, **embedding**, **rerank**, **vision** (image input), **speech-to-text**, **text-to-speech**, **OCR / document parsing**, **video understanding**, **decision** (classification scoring). | P0 (chat, embedding) · P1 (rerank, vision, STT, TTS, OCR) · P2 (video, decision) | Each capability has a typed contract and a conformance suite. |
| FR-MOD-003 | A workspace admin adds a provider and creates one or more named instances (API key, base URL, region, extra settings). Several instances of one provider may coexist. | P0 | Two instances of the same provider with different keys work independently. |
| FR-MOD-004 | Credentials are encrypted at rest, never returned by any API after creation (masked), and never logged. | P0 | API responses show only a masked suffix; logs and traces contain no secret. |
| FR-MOD-005 | **Check connection** validates an instance before and after saving, with a provider-specific minimal call and a 7-second default timeout. | P0 | Invalid key returns a clear, non-secret error message. |
| FR-MOD-006 | Models are discovered from the provider's listing API when available, otherwise from a preset catalogue shipped with the plugin; locally hosted models can be added manually with type and context size. | P0 | Listing shows discovered and preset models; a manually added local model is usable. |
| FR-MOD-007 | Each model carries metadata: capabilities, context window, maximum output tokens, embedding dimensions (and selectable dimensions), reasoning support, tool-calling support, structured-output support. | P0 | Metadata drives UI filtering and token budgeting. |
| FR-MOD-008 | Models can be enabled and disabled per instance; disabled models are not selectable. | P1 | Disabled model disappears from selectors and is rejected by the API. |
| FR-MOD-009 | Workspace **default models** per capability: chat, embedding, rerank, vision, speech-to-text, text-to-speech, OCR. Features fall back to the default when none is chosen. | P0 | Creating a dataset without choosing an embedding model uses the default. |
| FR-MOD-010 | Platform-level default models can be preconfigured by the operator and offered to new workspaces. | P1 | New workspace starts with operator defaults when configured. |
| FR-MOD-011 | Chat supports streaming, tool calling, structured (JSON-schema) output, image input, and separation of reasoning ("thinking") content from answer content. | P0 (streaming, tools) · P1 (rest) | Reasoning text never appears inside the answer field. |
| FR-MOD-012 | Calls are resilient: bounded retries with exponential backoff and jitter for transient and rate-limit errors, per-instance concurrency and rate limits, request timeouts, circuit breaking. | P0 | A 429 with `Retry-After` is honoured; a failing instance trips the breaker. |
| FR-MOD-013 | **Model groups**: an ordered list of models used as a failover chain; if the first fails or is rate-limited the next is tried. | P2 | With the primary down, requests succeed on the secondary and the event is recorded. |
| FR-MOD-014 | Token usage (input, output, cached, reasoning) and call counts are recorded per workspace, user, model and feature. | P0 | Usage report totals match recorded calls in a controlled test. |
| FR-MOD-015 | Where the provider exposes it, an instance's account balance can be displayed. | P3 | Balance shows for a supporting provider and is hidden otherwise. |
| FR-MOD-016 | Token counting uses the model's own tokenizer when known, with a documented fallback tokenizer otherwise. | P0 | Budgeting never exceeds the model context window in tests with known tokenizers. |
| FR-MOD-017 | First-party provider plugins at GA: OpenAI, Azure OpenAI / Azure AI Foundry, Anthropic, Google Gemini, Amazon Bedrock, Ollama, and a generic **OpenAI-compatible** provider (covers vLLM, LM Studio, LocalAI, gateway and router services). Rerank: a generic HTTP rerank provider (Cohere/Jina/Voyage-style and text-embeddings-inference). | P0 (OpenAI, OpenAI-compatible, Ollama) · P1 (rest) | Each passes the provider conformance suite. |
| FR-MOD-018 | A playground lets an admin send a test prompt, embedding, rerank, transcription or synthesis request to any configured model. | P2 | Request returns output and usage. |

---

## 3. Datasets (FR-DS)

A **dataset** is a collection of documents processed with one configuration and searched with one embedding model.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-DS-001 | Create, list (search, sort, paginate), view, update and delete datasets. Name is unique per owner; maximum 128 characters. | P0 | Duplicate name is rejected with a field error. |
| FR-DS-002 | Basic settings: name, description, avatar (≤ 4 MB), primary language, sharing scope, embedding model, retrieval priority. | P0 | Settings persist and are returned by the API. |
| FR-DS-003 | The embedding model can be changed freely while the dataset has no chunks. Once chunks exist, a change requires a compatibility check on a sample of stored vectors: identical dimensions and mean cosine similarity ≥ 0.90 against re-embedded samples; otherwise the change is refused. A change never re-embeds automatically. | P1 | Incompatible model is refused and the previous selection is kept. |
| FR-DS-004 | An explicit **re-embed** operation rebuilds all vectors with a new model as a background job with progress, without downtime for search. | P2 | During re-embedding, search keeps working on the old vectors; switch is atomic. |
| FR-DS-005 | **Retrieval priority** (0–100, default 0) is added to the relevance score of the dataset's chunks when several datasets are searched together. | P1 | With priority 10 on dataset A, equal-scoring chunks from A rank above B. |
| FR-DS-006 | **Parsing mode** is either a built-in template (FR-CHUNK-010) or a specific published version of a custom ingestion pipeline (FR-ING-030). Publishing a new pipeline version does not change datasets that pinned an earlier one. | P0 (built-in) · P1 (custom) | Dataset keeps using the pinned version until changed. |
| FR-DS-007 | Changing parsing configuration affects only documents parsed afterwards; an **apply to existing documents** action re-parses selected or all documents. | P0 | Existing chunks are unchanged until re-parse. |
| FR-DS-008 | A dataset overview shows document count, chunk count, token count, total size, ingestion status summary, and last update. | P0 | Counts match the stored state after ingestion and deletion. |
| FR-DS-009 | Deleting a dataset deletes its documents, chunks, vectors, artifacts and stored files (subject to FR-FILE-006), as a background job that is safe to retry. | P0 | No orphaned chunk or blob remains after deletion completes. |
| FR-DS-010 | **Tag sets**: a dataset can be designated as a tag source; other datasets reference it to auto-tag chunks (FR-ENR-003). Tags can be listed, renamed, merged and deleted with counts. | P2 | Renaming a tag updates all chunks carrying it. |
| FR-DS-011 | **Metadata management**: view the union of metadata fields across documents with value counts; add, rename and delete fields; edit values per document or in bulk. | P1 | Bulk update changes all selected documents and their chunk filters. |
| FR-DS-012 | **Auto-metadata configuration** per dataset: generated fields (name, description, type, allowed values) and built-in fields (`file_name`, `update_time`). | P1 | Newly parsed documents receive values for configured fields. |
| FR-DS-013 | **Dataset versions**: commit the current state of a dataset's files with a message, list commits, diff two commits, view uncommitted changes, and read a file as of a commit. | P3 | A diff lists added, modified and removed files between two commits. |
| FR-DS-014 | **Ingestion log** per dataset: one entry per ingestion run with status, duration, stage timings, counts, error; drill-down to stage messages; filter by status and date; retention configurable (default 30 days). | P0 | A failed run shows the failing stage and error text. |
| FR-DS-015 | Datasets link to data sources (FR-CON) for synchronised content; the link is managed from the dataset and from the data source. | P2 | Linking starts synchronisation on the next schedule. |

---

## 4. File manager (FR-FILE)

A workspace-level store of folders and files, independent of datasets, so that one file can feed several datasets.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-FILE-001 | Create folders, upload files (drag-and-drop, multi-select, folder upload), rename, move, download and delete. | P1 | Folder upload preserves the tree. |
| FR-FILE-002 | Configurable limits: maximum file size (default 1 GiB), maximum files per upload request (default 32), allowed extensions. Uploads stream to storage without buffering whole files in memory. | P0 | Oversize upload is rejected early with a clear error; memory stays bounded for a 1 GiB upload. |
| FR-FILE-003 | **Link to datasets**: link one or more files to one or more datasets; each link creates a document in the target dataset. | P1 | Linking a file to two datasets yields two documents sharing one stored blob. |
| FR-FILE-004 | Files are stored content-addressed (SHA-256) per workspace so identical uploads share storage. | P1 | Uploading the same bytes twice stores one blob. |
| FR-FILE-005 | Batch move and batch delete; breadcrumb navigation; search by name. | P1 | Batch delete removes all selected items or reports each failure. |
| FR-FILE-006 | Deleting a file unlinks and deletes its documents; a blob is removed only when no file or document references it. | P1 | Blob persists while another file references it. |
| FR-FILE-007 | In-browser preview for PDF, images, text, Markdown, HTML (sanitised), Office documents (converted), audio and video. | P1 | Preview renders without downloading the original for supported types. |
| FR-FILE-008 | Uploaded content is scanned by an optional malware-scanning hook before it becomes available, whichever way it arrives (upload, file manager, URL import, connector). | P2 | A flagged upload is quarantined, reported to the workspace's owners and admins and in the audit log, and never parsed; when the scanner cannot answer, the deployment's choice applies: refuse the upload (the default) or keep it unscanned and audit that. |

---

## 5. Documents and ingestion (FR-ING)

A **document** is one source file inside a dataset. **Ingestion** turns it into indexed chunks by running a **pipeline**: Parse → Chunk → Enrich → (Compile) → Embed → Index.

### 5.1 Document lifecycle

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-ING-001 | Add documents by upload, by linking workspace files, from a URL (fetched and stored), or from a connector. | P0 (upload) · P1 (rest) | Each path yields a document in state *Pending*. |
| FR-ING-002 | Document states: *Pending* → *Queued* → *Running* (with stage and percentage) → *Succeeded* / *Failed* / *Cancelled*. Transitions are atomic and recorded. | P0 | Illegal transitions are impossible; history shows each change. |
| FR-ING-003 | Start parsing for one or many documents; optionally start automatically on upload. | P0 | Bulk start queues every selected document once. |
| FR-ING-004 | Cancel a queued or running ingestion; cancellation takes effect within 10 seconds and leaves the previous indexed version, if any, searchable. | P0 | After cancel, search returns the earlier version's chunks. |
| FR-ING-005 | Re-parse replaces a document's chunks **atomically**: the new version becomes searchable in one step and the old one is removed afterwards. Search never sees a partial or empty document during re-parse. | P0 | Continuous search during re-parse always returns exactly one complete version. |
| FR-ING-006 | Failed stages retry automatically with backoff (default 3 attempts) and resume from the last completed stage; a manual **retry** resumes rather than restarts. | P0 | A failure injected in Embed does not repeat Parse on retry. |
| FR-ING-007 | Per-document enable/disable: disabled documents stay indexed but are excluded from retrieval. | P0 | Disabled document yields no hits. |
| FR-ING-008 | Per-document overrides of parsing configuration and page ranges. | P1 | Override applies to that document only. |
| FR-ING-009 | Rename, delete (with its chunks and artifacts), download original, view metadata, edit metadata. | P0 | Delete removes all chunks; download returns identical bytes. |
| FR-ING-010 | Progress is live: stage, percentage, counts (pages, chunks, tokens), and human-readable messages, pushed to the UI. | P0 | UI shows progress within 2 seconds of a change. |
| FR-ING-011 | A workspace-wide **ingestion task list** shows queued and running work, with bulk stop and remove. | P1 | Stopping tasks from the list cancels them. |
| FR-ING-012 | Ingestion is idempotent: re-running with unchanged content and configuration reuses cached parse results and embeddings. | P1 | Second run of an unchanged document makes no embedding calls. |
| FR-ING-013 | Limits per ingestion run are configurable: maximum pages (no default cap), maximum embedded images (default 1,024), maximum image bytes per image (default 32 MiB) and per run (default 1 GiB). Exceeding a limit skips the excess with a warning rather than failing the run. | P1 | A document with 2,000 images ingests with a warning listing skipped items. |
| FR-ING-014 | Concurrency controls: parallel ingestion jobs per worker (default 1), parallel pages per process (default 2), per-workspace fairness so one workspace cannot starve others. | P0 | Two workspaces submitting together both make progress. |

### 5.2 Pipelines

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-ING-020 | A **pipeline** is a directed graph of typed stages: **Begin → Parser → Chunker → Transformer? → Compiler? → Indexer**. Exactly one Parser, one Chunker and one Indexer; at most one Transformer and one Compiler. | P0 | Invalid graphs are rejected at save with a checklist of problems. |
| FR-ING-021 | **Built-in pipelines** ship read-only, one per template in FR-CHUNK-010, parameterised by the dataset's parsing configuration. | P0 | Each template is selectable without creating a pipeline. |
| FR-ING-030 | **Custom pipelines** are built on a visual canvas, saved as drafts, validated, and **published** as immutable numbered versions. Only published versions can be selected by datasets. | P1 | Draft is not selectable; published version is immutable. |
| FR-ING-031 | **Test run**: execute a draft or published pipeline on a sample file and inspect each stage's output (parsed blocks, chunks, enrichments) without writing to any dataset. | P1 | Test run leaves the index unchanged. |
| FR-ING-032 | Pipelines can be exported and imported as a versioned JSON document; import reports missing models or template groups. | P1 | Export → import reproduces an equivalent pipeline. |
| FR-ING-033 | Pipelines have a sharing scope (FR-ID-020). | P1 | Shared pipeline is selectable by members. |

---

## 6. Parsing (FR-PARSE)

Parsing converts a file into a structured document: ordered blocks (headings, paragraphs, lists, tables, figures, formulas, captions) with page numbers and bounding boxes where the format has them.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-PARSE-001 | Supported formats: PDF; DOCX, DOC; XLSX, XLS, CSV, TSV; PPTX, PPT; TXT, Markdown, HTML, JSON, XML, EPUB; EML, MSG; PNG, JPEG, TIFF, BMP, WEBP, GIF, SVG; WAV, MP3, AAC, FLAC, OGG, M4A; common source-code extensions as text. Video (MP4, MOV) through a vision model. | P0 (PDF text, DOCX, TXT, MD, HTML, CSV, XLSX) · P1 (rest) · P2 (video) | Fixture file of each type produces the expected block structure (golden test). |
| FR-PARSE-002 | Character-set detection for text formats; malformed input degrades gracefully with a warning. | P0 | A Windows-1252 text file parses without mojibake. |
| FR-PARSE-010 | **PDF — layout-aware parsing** (default): text extraction with coordinates, page rendering, OCR for scanned or image-only regions, layout recognition (title, text, list, table, figure, caption, header, footer, formula, reference), table-structure recognition to HTML tables, reading-order reconstruction including multi-column pages, cross-page paragraph and table merging, figure–caption association. | P1 | On the layout fixture set: reading-order accuracy ≥ 0.95, table cell F1 ≥ 0.90. |
| FR-PARSE-011 | **PDF — plain text mode**: fast extraction without OCR or layout models. | P0 | A text PDF parses at ≥ 60 pages/min on one worker. |
| FR-PARSE-012 | PDF options: multi-column recognition on/off; remove original table of contents; remove repeated headers and footers; page ranges (several allowed); extract PDF outline as headings. | P1 | Page range 3–5 yields blocks only from those pages. |
| FR-PARSE-013 | **Alternative PDF parsers** are selectable per dataset or document when their plugins are configured: a vision-language model (page image → Markdown), and remote document-intelligence services (for example Azure AI Document Intelligence, Docling, MinerU, PaddleOCR-based services). | P1 (VLM, one remote) · P2 (others) | Each alternative returns the common structured model and passes the parser conformance suite. |
| FR-PARSE-014 | The platform reports which parser back-ends are available in the deployment so the UI offers only usable options. | P1 | Unavailable back-end is not offered. |
| FR-PARSE-020 | **Word**: paragraphs with heading levels, lists, tables (to HTML), embedded images, headers/footers (removable), footnotes, comments excluded by default. | P0 | Heading hierarchy is preserved in blocks. |
| FR-PARSE-021 | **Spreadsheets**: each sheet as a table; header row detection; merged cells resolved; choice of row-per-chunk or HTML table output; formulas evaluated to cached values. | P0 | Merged header cells repeat correctly across columns. |
| FR-PARSE-022 | **Presentations**: per slide — title, text, tables, notes, images; optional slide rendering for vision description. | P1 | Each slide yields one section with its number. |
| FR-PARSE-023 | **HTML**: main-content extraction, boilerplate removal (optional), headings, lists, tables, links preserved as text; scripts and styles removed. | P0 | Navigation and footer are excluded when removal is on. |
| FR-PARSE-024 | **Markdown / text / JSON / XML / EPUB**: structure preserved (headings, code fences, tables); JSON arrays of objects may be parsed as rows. | P0 | Fenced code is never split mid-fence. |
| FR-PARSE-025 | **Email**: headers (from, to, cc, subject, date), body (HTML → text), attachments parsed recursively by their own parsers. | P1 | An email with a PDF attachment yields body and attachment blocks. |
| FR-PARSE-026 | **Images**: OCR (default on) and/or vision description; at least one must be enabled. | P1 | An image with text yields searchable text. |
| FR-PARSE-027 | **Audio**: transcription through a speech-to-text model, with timestamps when the model provides them. | P1 | Transcript chunks carry start and end times. |
| FR-PARSE-030 | **Vision enhancement** (shared option): a vision model describes figures and, optionally, tables; the description is attached to the block. Configurable model and prompt. | P1 | Figure block gains a description field used for retrieval. |
| FR-PARSE-031 | Embedded images are extracted, stored, and referenced from blocks and chunks; thumbnails are generated. | P1 | Chunk shows its image; thumbnail endpoint returns it. |
| FR-PARSE-032 | A document thumbnail (first page or slide) is generated at upload. | P1 | Thumbnail is available before parsing finishes. |
| FR-PARSE-040 | Parsing runs isolated from the main worker process so that a crash or runaway memory in a native component fails only that document. | P1 | A fixture that crashes the parser fails one document; the worker keeps running. |

---

## 7. Chunking (FR-CHUNK)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-CHUNK-001 | **Token chunker**: split at configured delimiters, then merge adjacent segments up to the **recommended chunk size** (default 512 tokens; range 64–8,192). The size is a target: an indivisible segment may exceed it. | P0 | No chunk exceeds the target unless it is a single indivisible segment. |
| FR-CHUNK-002 | **Overlap** as a percentage of chunk size (default 0; range 0–50): the tail of one chunk starts the next. | P0 | With 20 % overlap, consecutive chunks share ≈ 20 % of tokens. |
| FR-CHUNK-003 | **Delimiters**: an ordered, editable list (default: newline; plus sentence-ending punctuation for Latin and CJK scripts); custom strings and back-quoted multi-character delimiters supported. | P0 | Custom delimiter `##` splits at every occurrence. |
| FR-CHUNK-004 | Tables and figures are kept whole as their own chunks; **table context window** and **image context window** (tokens, default 0) attach surrounding text. | P1 | With window 128, a table chunk includes up to 128 tokens before and after. |
| FR-CHUNK-005 | **Parent-child chunks**: optional second-level split of each chunk into smaller child chunks by a child delimiter; children are embedded and matched, parents are returned as context. | P1 | A child hit returns its parent text once, however many children matched. |
| FR-CHUNK-006 | **Title chunker — Hierarchy mode**: build a heading tree using per-level regular-expression rules (H1–H5) or detected headings; emit chunks at a chosen heading level; each chunk carries its full heading path; options: chunk token limit, separate parent-heading content, first chunk as global context. | P1 | Chunk text begins with `Part > Chapter > Section`. |
| FR-CHUNK-007 | **Title chunker — Group mode**: group content at a chosen (or automatically chosen) heading level and merge adjacent small sections up to the token limit, without prefixing the full path. | P1 | Adjacent short sections are merged under the limit. |
| FR-CHUNK-008 | Several heading rule sets can be defined for different numbering styles and languages; the best-matching set is chosen per document. | P1 | A document with "Article N" headings selects the matching rule set. |
| FR-CHUNK-010 | **Built-in templates** and their behaviour: | | |
| | **General** — token chunker over any supported format. | P0 | |
| | **Q&A** — each question–answer pair is one chunk; sources: two-column spreadsheets/CSV, delimited text, Markdown or Word with question headings. | P1 | Each pair → one chunk with question indexed separately. |
| | **Table** — each row is one chunk; column names become field labels; **column roles** per column: *Indexing* (in chunk text), *Metadata* (filter only), *Both*; default *Auto* = Both for all. Enables SQL-style question answering (FR-RET-040). | P1 | A *Metadata*-only column is absent from chunk text and usable as a filter. |
| | **Manual** — heading-driven chunks for manuals with clear section hierarchy. | P1 | |
| | **Paper** — title, authors and abstract kept together; sections become chunks; references handled separately. | P1 | Abstract is one chunk. |
| | **Book** — chapter and section detection with table-of-contents removal. | P1 | |
| | **Laws** — article and clause boundaries with hierarchical numbering preserved. | P1 | |
| | **Presentation** — one chunk per slide or page, with slide image. | P1 | |
| | **Picture** — one chunk per image from OCR and/or vision description. | P1 | |
| | **One** — the whole document as a single chunk. | P0 | |
| | **Audio** — chunks from the transcript. | P1 | |
| | **Email** — headers, body and attachments chunked with message context. | P1 | |
| FR-CHUNK-011 | A help panel describes each template, its supported formats and an example. | P1 | Panel is shown beside the template selector. |
| FR-CHUNK-020 | Every chunk records: text, source document, order, page number(s) and bounding boxes (when available), heading path, block kinds contained, token count, image reference, and its parent (when child). | P0 | Chunk viewer highlights the exact source region for PDF chunks. |
| FR-CHUNK-021 | Chunk identifiers are deterministic for the same document content and configuration. | P1 | Re-parsing unchanged content yields identical ids. |

---

## 8. Enrichment (FR-ENR)

Optional model-driven steps after chunking (the **Transformer** stage). Each is independently switchable and uses a chosen chat model.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-ENR-001 | **Auto-keywords**: generate N keywords or phrases per chunk (N configurable, default 0 = off, range 0–30); editable prompt. | P1 | Each chunk has ≤ N keywords in the content language. |
| FR-ENR-002 | **Auto-questions**: generate N questions each chunk answers (default 0 = off, range 0–10); editable prompt. | P1 | Questions are stored and searchable. |
| FR-ENR-003 | **Auto-tags**: assign up to N tags per chunk from a referenced tag set, using retrieval over tagged examples with a model fallback. | P2 | Assigned tags are members of the tag set. |
| FR-ENR-004 | **Contextual summary**: generate a concise, source-faithful summary situating each chunk in its document; editable prompt. | P1 | Summary introduces no fact absent from the document (evaluated on the test set). |
| FR-ENR-005 | **Metadata extraction**: fill the dataset's generated fields per document, respecting type and allowed values. | P1 | A field with allowed values never receives another value. |
| FR-ENR-006 | Enrichment calls are batched, rate-limited, cached by content hash, and their cost is recorded. | P1 | Re-running on unchanged chunks makes no model calls. |
| FR-ENR-007 | A failure in one enrichment does not discard the chunk; the failure is logged and the run completes with a warning unless the stage is marked required. | P1 | Chunk is indexed without the failed field. |

---

## 9. Indexing (FR-IDX)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-IDX-001 | Every chunk is indexed for **full-text** and **vector** search. | P0 | Both a keyword-only and a vector-only query find the chunk. |
| FR-IDX-002 | **Embedded field** selection: processed text (default), generated questions, or contextual summary; multiple may be combined. | P1 | Selecting *questions* embeds question text. |
| FR-IDX-003 | **Filename embedding weight** (0–1, default 0.1): the document title vector is blended into each chunk vector with this weight. | P1 | Weight 0 yields a pure content vector. |
| FR-IDX-004 | Embedding requests are batched by token budget, respect model input limits (over-long inputs are truncated with a warning), and are retried on transient errors. | P0 | An over-long chunk is embedded truncated and flagged. |
| FR-IDX-005 | Indexed fields include: text, title, keywords, questions, tags, summary, metadata, positions, order, availability, dataset priority, tag features, content language. | P0 | Each is usable as documented in retrieval. |
| FR-IDX-006 | Language-appropriate text analysis for full-text search, including CJK segmentation. | P0 (Latin scripts) · P1 (CJK and others) | A Chinese query matches Chinese content without spaces. |
| FR-IDX-007 | Datasets with different embedding dimensions coexist; searching several datasets together requires the same embedding model, and the API rejects mixed selections with a clear message. | P0 | Mixed-model selection returns a validation error. |

---

## 10. Chunk management (FR-CHK)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-CHK-001 | List a document's chunks in reading order with search, pagination and availability filter. | P0 | Listing order equals document order. |
| FR-CHK-002 | Side-by-side **chunk viewer**: the original document (PDF pages or converted preview) beside the chunk list; selecting a chunk scrolls to and highlights its source region, and clicking a region selects its chunk. | P1 | Highlight coordinates match the source block. |
| FR-CHK-003 | Edit a chunk's text, keywords, questions and tags; edits re-embed and re-index that chunk immediately. | P0 | Edited text is searchable within 5 seconds. |
| FR-CHK-004 | Add a chunk manually to a document; delete chunks singly or in bulk. | P0 | Manual chunk is retrievable; deleted chunk is not. |
| FR-CHK-005 | Enable or disable chunks singly or in bulk; disabled chunks are excluded from retrieval. | P0 | Disabled chunk yields no hits. |
| FR-CHK-006 | Manual edits survive until the next re-parse; the UI warns before re-parsing a document with manual edits. | P1 | Warning lists the number of edited chunks. |
| FR-CHK-007 | View parsed output (blocks before chunking) for a document, for debugging parsing. | P1 | Blocks are shown with kind and position. |

---

## 11. Knowledge compilation (FR-KC)

**Knowledge compilation** uses a language model to build structured **artifacts** from chunks, at document level and at dataset level. Artifacts are browsable, editable where stated, and used during retrieval.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-KC-001 | A **compilation template** defines one artifact type and its rules; a **template group** bundles templates and is what a pipeline's Compiler stage references, together with the model to use. | P2 | A group with Tree and Wiki produces both artifacts. |
| FR-KC-002 | Built-in template types: **Tree**, **Page index**, **Mind map**, **Graph**, **Timeline**, **Wiki**, **Skills**. Each ships with default prompts and rules that can be edited. | P2 | Each type produces a valid artifact on the fixture corpus. |
| FR-KC-003 | **Global rules** per template: free-text instructions applied to every extraction call (language, scope, exclusions). | P2 | A rule "ignore appendices" measurably reduces appendix content. |
| FR-KC-010 | **Tree**: cluster chunks by semantic similarity and summarise recursively into a hierarchy; parameters: summarisation prompt, maximum tokens per summary, clustering threshold, clustering ratio; optional claim extraction (atomic statements with verbatim evidence and source chunk); option to re-chunk by tree leaves. | P2 | Each node summary is supported by its children (groundedness ≥ 0.85). |
| FR-KC-011 | **Page index**: a hierarchical index following the document's own structure (chapters, sections, pages), with a summary per node, for long structured documents. | P2 | Index nodes map to page ranges of the source. |
| FR-KC-012 | **Mind map**: central topic and branches extracted from a document or a set of chunks. | P2 | Output is a tree with a single root. |
| FR-KC-013 | **Graph**: entities and relations extracted under an entity specification and a relation specification (types, descriptions, examples); entity resolution merges duplicates across chunks and documents; each entity and relation keeps source references. | P2 | Duplicate mentions of one entity resolve to one node. |
| FR-KC-014 | **Timeline**: dated events extracted with normalised dates, descriptions and sources, ordered chronologically. | P2 | Events sort correctly across mixed date formats. |
| FR-KC-015 | **Wiki**: a set of interlinked pages for a dataset — a **blueprint** (planned topics and page hierarchy) is produced first, then pages are written from extracted entities, concepts and claims; pages are updated incrementally as documents are added, changed or removed; pages keep citations to source chunks. | P2 | Adding a document updates only affected pages. |
| FR-KC-016 | **Skills**: a navigable hierarchical directory of the dataset with a summary at every level, designed for an agent to descend from summaries to source documents. | P2 | Navigation from the root reaches every document. |
| FR-KC-020 | Compilation runs after chunking for document-level artifacts and as **background jobs** for dataset-level artifacts; document parsing completes without waiting for dataset-level work. | P2 | Document shows *Succeeded* while dataset compilation is *Running*. |
| FR-KC-021 | **Compilation status** per dataset: pending, running, last success, errors, backlog size. | P2 | Status endpoint reflects the scheduler's state. |
| FR-KC-022 | Artifacts can be listed, viewed (graph visualisation, tree, mind map, timeline, wiki reader), searched, and — for wiki pages and summaries — edited; edits are kept until the page is regenerated and are flagged as manual. | P2 | Manual edit persists across an unrelated document's ingestion. |
| FR-KC-023 | Regenerate one artifact, one document's artifacts, or all artifacts of a dataset; delete artifacts. | P2 | Regeneration replaces the artifact atomically. |
| FR-KC-024 | Deleting or re-parsing a document removes or updates its contribution to dataset-level artifacts. | P2 | Removed document's claims disappear from wiki pages after the next compile. |
| FR-KC-025 | Compilation concurrency is bounded per worker and per workspace; cost is recorded per run. | P2 | Two datasets compiling together respect the configured pool size. |
| FR-KC-030 | Artifacts take part in retrieval: tree summaries and wiki pages are searchable chunks of their own kind; navigation, structure and claims are exposed as tools to agentic retrieval (FR-RET-050); graph retrieval expands a query to related entities and their source chunks. | P2 | A question answered only by a summary retrieves the summary chunk. |

---

## 12. Retrieval (FR-RET)

### 12.1 Core retrieval

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-RET-001 | **Hybrid retrieval** over one or more datasets combining full-text and vector search. | P0 | Result set contains keyword-only and semantic-only matches. |
| FR-RET-002 | **Keyword similarity weight** (0–1, default 0.7): the final relevance is `weight × keyword similarity + (1 − weight) × vector similarity`. | P0 | Weight 1.0 orders purely by keyword similarity. |
| FR-RET-003 | **Similarity threshold** (0–1, default 0.2): results below it are discarded. | P0 | Raising the threshold never adds results. |
| FR-RET-004 | **Rerank candidates** (default 64; range 1–1,024): the number of candidates scored in the ranking stage. **Top N** (default 8): the number of results returned or passed to the model. | P0 | Top N ≤ candidates always holds. |
| FR-RET-005 | **Rerank model** (optional): when selected, the model's relevance score replaces vector similarity in the formula. | P1 | With a reranker, order follows `weight × keyword + (1 − weight) × rerank score`. |
| FR-RET-006 | Alternative fusion strategy **reciprocal rank fusion** selectable per request; the strategy is a plugin point. | P1 | RRF result order matches the reference formula on a fixture. |
| FR-RET-007 | Query analysis: normalisation, tokenisation, term weighting, synonym expansion, phrase proximity boosting; field boosts favour keywords, questions and titles over body text. | P0 | A query term present only in a chunk's keywords outranks a body-only match. |
| FR-RET-008 | If the first pass finds nothing, a relaxed second pass runs with a lower term-match floor, and a stricter vector floor so that the looser keyword match is not padded with weak neighbours. | P0 | A near-miss query returns results on the second pass. |
| FR-RET-009 | **Dataset priority** and **tag-feature** scores are added to relevance as rank features. | P1 | See FR-DS-005. |
| FR-RET-010 | **Metadata filtering**: *manual* (explicit conditions with operators: equals, not equals, contains, not contains, starts with, ends with, in, not in, greater/less than (or equal), is empty, is not empty; combined with AND/OR), *automatic* (a model derives conditions from the question and the available fields), and *semi-automatic* (automatic restricted to chosen fields). | P1 | Manual filter `year ≥ 2024` excludes older documents; automatic filter extracts the same condition from "reports since 2024". |
| FR-RET-011 | Restrict retrieval to given documents. | P0 | Only listed documents contribute. |
| FR-RET-012 | **Cross-language retrieval**: the query is translated to selected languages and all variants are searched. | P1 | An English query retrieves Chinese content. |
| FR-RET-013 | **Keyword analysis**: a model extracts key terms from the question to strengthen the full-text query. | P1 | Enabled analysis adds terms visible in the trace. |
| FR-RET-014 | **Parent expansion**: child-chunk hits are replaced by their parents, de-duplicated. | P1 | See FR-CHUNK-005. |
| FR-RET-015 | **Structure-aware expansion**: when a document has a compiled outline, hits may be expanded to their enclosing section within a token budget. | P2 | Expansion never exceeds the budget. |
| FR-RET-016 | Results include, per chunk: text, highlighted text, document id and name, dataset id, page numbers and positions, image reference, the three scores (final, keyword, vector/rerank), and metadata; plus per-document aggregates. | P0 | All fields present in API and UI. |
| FR-RET-017 | Pagination over ranked results is stable for a given query within the candidate window. | P0 | Page 2 never repeats page 1 items. |
| FR-RET-018 | Regular-expression search over chunk text within a scope, ordered by document and reading order, capped at a configurable number of hits (default 30). | P2 | Pattern matches are returned in reading order. |

### 12.2 Retrieval testing

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-RET-020 | A **retrieval test** page per dataset: enter a query, adjust every parameter in 12.1, and inspect ranked chunks with all scores and highlights. | P0 | Changing a parameter re-runs and shows the new ranking. |
| FR-RET-021 | Test queries and settings can be saved; results can be compared between two parameter sets side by side. | P2 | Comparison shows rank changes per chunk. |
| FR-RET-022 | An **evaluation set** per dataset: questions with expected documents or passages; run it to compute recall@k, MRR and nDCG, with history. | P2 | Metrics are reproducible for unchanged data and settings. |

### 12.3 Structured and web retrieval

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-RET-040 | **SQL question answering** for Table-template datasets: the question is translated to a read-only query over the dataset's rows; results are returned as a table with row citations; falls back to hybrid retrieval when translation fails. | P2 | "How many orders in 2025?" returns the correct count from fixture data. |
| FR-RET-041 | **Web search augmentation** through a configurable web-search plugin; web results are labelled and cited separately from dataset content. | P1 | Web citations are distinguishable in the answer. |

### 12.4 Agentic retrieval

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-RET-050 | **Agentic mode**: a retrieval agent plans, searches and reads over several steps before answering. Tools: pattern search over chunks, keyword-ranked search, semantic search, metadata selection, deep read of a document's chunks with neighbours, navigation over compiled trees, structure and claim drill-down, optional web search, a scratch planner, a to-do list, and a sandboxed calculator/script tool. | P2 | A two-hop fixture question is answered with citations from both source documents. |
| FR-RET-051 | **Effort levels** Low, Medium, High, Ultra bound the number of steps, tool calls, tokens and wall time. | P2 | Each level stops within its budget. |
| FR-RET-052 | The agentic instruction template is editable per assistant and resettable to default. | P2 | Reset restores the shipped template. |
| FR-RET-053 | Agentic steps are streamed as progress (what is being searched or read) without exposing internal identifiers. | P2 | Progress events appear before the answer. |
| FR-RET-054 | Final answers cite every corpus- or web-backed statement; when evidence is missing the answer says so and reports what was searched. | P2 | Unsupported statements are flagged by the citation evaluator below the target rate. |

---

## 13. Chat assistants (FR-CHAT)

A **chat assistant** answers questions over selected datasets. A **conversation** is one thread of messages with one assistant.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-CHAT-001 | Create, list, view, update, duplicate and delete assistants. Settings: name, avatar, description, chat model and generation parameters, opening greeting, datasets. | P0 | Settings round-trip through the API. |
| FR-CHAT-002 | Generation parameters with presets (*Precise*, *Balanced*, *Creative*) and manual values: temperature, top-p, presence penalty, frequency penalty, maximum output tokens. | P0 | Preset sets the documented values. |
| FR-CHAT-003 | **System prompt** with a `{knowledge}` placeholder for retrieved content and user-defined **variables** (key, optional flag) supplied per request. | P0 | Missing required variable is rejected. |
| FR-CHAT-004 | Retrieval settings per assistant: every parameter of FR-RET-002…013. | P0 | Changing Top N changes the number of passages supplied. |
| FR-CHAT-005 | **Empty response**: optional fixed reply when retrieval finds nothing usable; when unset the model answers without context. | P0 | With it set and no hits, the fixed text is returned and no generation call is made. |
| FR-CHAT-006 | **Multi-turn optimisation**: rewrite the latest question into a self-contained query using conversation history. | P1 | "And the second one?" retrieves for the resolved question. |
| FR-CHAT-007 | **Citations**: answers carry structured citations linking sentences to chunks (document, page, position, score); toggle per assistant. | P0 | Each citation resolves to a chunk shown on hover and opens the source at the right page. |
| FR-CHAT-008 | Citations are produced by model-emitted source markers validated against the supplied passages, with a similarity-based fallback that attributes uncited sentences when above a confidence floor; at most 4 citations per sentence. | P0 | A marker pointing at a non-supplied source is dropped. |
| FR-CHAT-009 | Context assembly fits the model's context window: system prompt, history (most recent first, within a budget), and passages in rank order until the budget is reached. | P0 | No request exceeds the model limit; truncation is recorded. |
| FR-CHAT-010 | Streaming responses with: answer deltas, reasoning deltas (separately), citations, retrieval summary, usage, and a final event; cancellable by the client. | P0 | Cancelling stops model generation within 1 second. |
| FR-CHAT-011 | **Thinking mode** per message: **Naive** (single retrieval then answer) or **Agentic** (FR-RET-050) with effort level. | P0 (Naive) · P2 (Agentic) | Mode is selectable beside the message box and recorded on the message. |
| FR-CHAT-012 | Web search toggle per message, available when a provider is configured (FR-RET-041). | P1 | Toggle hidden when no provider is configured. |
| FR-CHAT-013 | Attach files to a message (images for vision models; documents parsed on the fly and used only for that conversation). | P1 | Attached PDF content is answerable without adding it to a dataset. |
| FR-CHAT-014 | Conversations: create, list, rename (auto-titled from the first exchange), delete singly or in bulk; delete an individual message pair; regenerate the last answer; edit and resend the last question. | P0 | Regenerate replaces the last assistant message. |
| FR-CHAT-015 | Message feedback: thumbs up/down with optional comment, stored and exportable. | P1 | Feedback is retrievable per assistant. |
| FR-CHAT-016 | **Text-to-speech** playback of answers and **voice input** by transcription, when the respective models are configured. | P2 | Audio stream starts before synthesis completes. |
| FR-CHAT-017 | **Related questions**: suggest follow-ups after an answer. | P2 | Three suggestions shown; clicking sends one. |
| FR-CHAT-018 | **Multi-model comparison**: send one question to up to three model configurations side by side. | P2 | Three columns stream independently. |
| FR-CHAT-019 | **Publish and embed**: a public page and an embeddable widget per assistant, protected by embed tokens (FR-ID-031), with optional allowed-origin list. | P1 | Widget works on an allowed origin and is blocked elsewhere. |
| FR-CHAT-020 | Assistants can run without any dataset as a plain model chat. | P0 | No retrieval call is made. |
| FR-CHAT-021 | Answers render Markdown, tables, code with highlighting, mathematics and diagrams; model output is sanitised before rendering. | P0 | Script content in model output is not executed. |

---

## 14. Search apps (FR-SRCH)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-SRCH-001 | Create, configure, list and delete **search apps**: datasets, metadata filter, similarity threshold, keyword weight, rerank candidates, rerank model. | P2 | Search returns ranked chunks grouped by document. |
| FR-SRCH-002 | Optional generated features with a chosen chat model: **AI summary** of results with citations, **related searches**, **query mind map**. | P2 | Each feature can be toggled independently. |
| FR-SRCH-003 | Result list with document filter, highlight, preview of the source at the matched position, and pagination. | P2 | Selecting a document filters the list. |
| FR-SRCH-004 | Public share page and embeddable widget protected by embed tokens. | P2 | As FR-CHAT-019. |

---

## 15. Agents and workflows (FR-AGT)

An **agent** is a workflow drawn on a canvas: **nodes** connected by edges, sharing **variables**. It is executed as a **run** inside a **session**.

### 15.1 Authoring

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-AGT-001 | Visual canvas editor: add, connect, configure, group, duplicate and delete nodes; pan, zoom, auto-layout, undo/redo, copy/paste, keyboard shortcuts, minimap. | P1 | A 100-node graph stays interactive (NFR-PERF-020). |
| FR-AGT-002 | Create from blank or from a **template**; a template gallery ships with at least 12 templates covering Q&A, customer support, research, SQL assistant, document generation, and multi-agent patterns. | P1 | Each shipped template runs on the fixture workspace. |
| FR-AGT-003 | **Variables**: system (`sys.query`, `sys.user_id`, `sys.conversation_turns`, `sys.files`, `sys.history`), conversation variables with types and defaults, environment variables (secret-capable), and node outputs. A variable picker inserts references; references are validated at save. | P1 | Reference to a missing output is reported in the checklist. |
| FR-AGT-004 | Save as **draft** (auto-save); **checklist** validation; **publish** creates an immutable numbered version with notes; list, view, rename, restore and delete versions. | P1 | Published runs use the published version, not the draft. |
| FR-AGT-005 | Export and import agents as versioned JSON; import maps or reports missing models, datasets, tools and credentials. | P1 | Round-trip preserves behaviour. |
| FR-AGT-006 | Tags and categories for agents; filter and search the list. | P2 | Filtering by tag narrows the list. |
| FR-AGT-007 | Sharing scope (FR-ID-020); the model used by a shared agent is resolved in the owner's workspace. | P1 | A member runs a shared agent without configuring models. |

### 15.2 Node catalogue

| ID | Node | Behaviour | Pri |
|---|---|---|---|
| FR-AGT-010 | **Begin** | Entry point. Mode: *Conversational*, *Task* or *Webhook*. Opening greeting. Input form fields: single-line text, paragraph, dropdown, number, boolean, file upload, JSON object; each with key, label, optional flag. | P1 |
| FR-AGT-011 | **Agent** | A model that reasons and calls tools: model and parameters, system prompt, user prompt with variable references, tools, MCP tools, sub-agents, message window size, maximum reflection rounds, retries and delay on error, tool timeout, citations on/off, structured output by JSON Schema. Outputs `content` and `structured`. | P1 |
| FR-AGT-012 | **Retrieval** | Query variable; source: datasets or memories; all retrieval parameters; outputs formatted context and structured results. Usable as a node or as an Agent tool. | P1 |
| FR-AGT-013 | **Message** | Emits text (streaming) composed of static text and variables; can attach generated files; optional *save to memory*. | P1 |
| FR-AGT-014 | **Await response** | Pauses the run and asks the user for input (free text or a form); resumes when answered. | P1 |
| FR-AGT-015 | **Switch** | Rule-based branching: ordered cases of conditions combined with AND/OR; operators: equals, not equal, greater than (or equal), less than (or equal), contains, not contains, starts with, ends with, is empty, not empty; a default branch. | P1 |
| FR-AGT-016 | **Categorize** | Model-based classification into named categories with descriptions and examples; one outgoing branch per category; default category; outputs the chosen name. With a decision model, categories are scored and the highest wins (≤ 16 categories per request, 30 s limit). | P1 |
| FR-AGT-017 | **Iteration** | Runs an inner workflow for each item of an array; maximum concurrency (0 or 1 = sequential); collects named outputs into arrays preserving input order. | P1 |
| FR-AGT-018 | **Loop** | Repeats an inner workflow with loop variables, a termination condition and a maximum count (default 10, range 1–100). | P1 |
| FR-AGT-019 | **Parallel** | Runs several branches concurrently and joins when all complete. | P2 |
| FR-AGT-020 | **Code** | Runs Python or JavaScript in the sandbox (FR-TOOL-020) with declared inputs and outputs. | P1 |
| FR-AGT-021 | **HTTP request** | Method, URL, headers, query, body with variables; timeout; retries; response parsing; protected against server-side request forgery. | P1 |
| FR-AGT-022 | **Execute SQL** | Runs read-only SQL against a configured external database (PostgreSQL, MySQL, SQL Server, others by plugin); row and time limits; connection test. SQL Server waits for a driver under a permissive licence (WP-8.10). | P2 |
| FR-AGT-023 | **Text processing** | Split by delimiter(s); merge by template. | P1 |
| FR-AGT-024 | **Data operations** | Select, filter, rename, append, remove keys on objects and arrays. | P2 |
| FR-AGT-025 | **List operations** | Filter, sort, take first/last N, deduplicate. | P2 |
| FR-AGT-026 | **Variable assigner** | Set, append, add, subtract, clear conversation or loop variables. | P1 |
| FR-AGT-027 | **Variable aggregator** | Merge outputs of alternative branches into one variable. | P1 |
| FR-AGT-028 | **Document generator** | Produce PDF, DOCX, XLSX, HTML, Markdown or TXT from content and a template; output is a downloadable attachment. | P2 |
| FR-AGT-029 | **Memory read / write** | Search a memory; save messages to a memory. | P2 |
| FR-AGT-030 | **Tool node** | Any registered tool (section 16) invoked directly as a step. | P1 |

### 15.3 Execution

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-AGT-040 | Run from the editor (**test run**) with live highlighting of the executing node, per-node inputs, outputs, duration, token usage and errors. | P1 | Trace panel shows every executed node in order. |
| FR-AGT-041 | **Debug a single node** with supplied inputs. | P1 | Node runs in isolation and shows its outputs. |
| FR-AGT-042 | Runs stream typed events: run started, node started, message delta, reasoning delta, tool call started/finished, node finished, input requested, run finished (with outputs, usage), run failed. | P1 | Event order is deterministic for a deterministic workflow. |
| FR-AGT-043 | Runs are **durable**: state is checkpointed at step boundaries; a run survives process restart and resumes from the last checkpoint. | P1 | Killing the worker mid-run and restarting completes the run without repeating finished nodes. |
| FR-AGT-044 | **Human-in-the-loop**: Await response and tool-approval requests suspend the run indefinitely at no compute cost and resume on reply. | P1 | A run suspended for 24 hours resumes correctly. |
| FR-AGT-045 | **Tool approval**: tools can be marked as requiring approval; the run pauses with the proposed call for the user to approve or reject. | P2 | Rejected call is reported to the model and the run continues. |
| FR-AGT-046 | Cancel a run; cancellation stops model and tool calls promptly and marks the run *Cancelled*. | P1 | Cancel takes effect within 2 seconds. |
| FR-AGT-047 | Error handling per node: retry count and delay, then *fail the run*, *continue with default output*, or *go to an error branch*. | P1 | A failing HTTP node routes to its error branch. |
| FR-AGT-048 | Limits per run: maximum steps (default 500), maximum wall time (default 30 min), maximum model tokens; exceeding a limit fails the run with a specific error. | P1 | An infinite loop stops at the step limit. |
| FR-AGT-049 | **Sessions**: conversational agents keep a session with message history and conversation variables; list, view, rename, delete sessions. | P1 | A new message continues the same session state. |
| FR-AGT-050 | **Run history and logs** per agent: status, duration, usage, inputs, outputs, full node trace; retention configurable. | P1 | A past run's trace can be replayed in the viewer. |
| FR-AGT-051 | **Webhook trigger**: per-agent URL; allowed methods; security (none, static token header, basic, HMAC signature, JWT) plus an IP allow-list; request schema (`application/json`); response mode *accepted* (202, continue in background) or *final* (wait and return outputs); multipart uploads are rejected with 501. Credentials can be rotated and revoked; webhook calls are logged. | P1 | A request failing signature validation gets 401 and a log entry. |
| FR-AGT-052 | **Scheduled trigger**: run a Task-mode agent on a cron schedule with a time zone. | P2 | Run starts within 60 seconds of the scheduled time. |
| FR-AGT-053 | **Publish and embed**: public page and widget per published agent, with an input form for Begin fields, protected by embed tokens. | P1 | As FR-CHAT-019. |
| FR-AGT-054 | File inputs: files uploaded to a run are available to nodes (`sys.files`), parsed on demand, and deleted with the session; they are not added to any dataset. | P1 | File content is usable by the Agent node; no dataset changes. |
| FR-AGT-055 | **Multi-agent**: an Agent node can call sub-agents (as tools), hand off control, or run agents sequentially or concurrently. | P2 | A supervisor delegating to two workers produces a combined answer. |
| FR-AGT-056 | Context management for long runs: automatic compaction of history (sliding window, summarisation, tool-result reduction) within the model's context window. | P1 | A 200-turn session never exceeds the context window. |

---

## 16. Tools, MCP and sandbox (FR-TOOL)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-TOOL-001 | A **tool catalogue** assembled from tool plugins, each tool declaring name, description, JSON-Schema parameters, required credentials and whether it has side effects. | P1 | Installing a tool plugin adds its tools to the catalogue. |
| FR-TOOL-002 | Built-in tools at GA: dataset retrieval; web search (pluggable providers: at least two, one of them key-less); web page fetch/extract; Wikipedia; arXiv; PubMed; GitHub search; HTTP request; Execute SQL; code execution; email send (SMTP); current time; calculator. | P1 | Each passes its tool contract test against a recorded fixture. |
| FR-TOOL-003 | Additional tools as optional plugins: financial data, translation, weather, scholarly search, crawlers, others. | P3 | — |
| FR-TOOL-004 | Tool credentials are stored per workspace, encrypted, and referenced by name from agents. | P1 | Exported agent contains no secret. |
| FR-TOOL-005 | All outbound tool HTTP is protected against server-side request forgery: private, loopback and link-local addresses are blocked by default with an operator allow-list. | P1 | A request to `169.254.169.254` is blocked. |
| FR-TOOL-010 | **MCP client**: register external Model Context Protocol servers per workspace (Streamable HTTP, SSE, stdio where the operator allows); list, test, import/export definitions; select individual tools for an Agent node; per-tool timeout; optional approval requirement. | P1 | Tools of a registered server appear in the Agent node's tool selector and are callable. |
| FR-TOOL-011 | MCP server authentication: none, static headers, OAuth 2.1 where supported. | P2 | A header-authenticated server is callable. |
| FR-TOOL-020 | **Code sandbox**: Python and JavaScript execution in an isolated environment with no access to platform secrets or internal network, bounded CPU, memory, time (default 30 s) and output size; optional package allow-list; files in and out as attachments. | P1 | Code attempting to read host files or reach internal addresses fails. |
| FR-TOOL-021 | Sandbox providers are plugins: local container runtime (default), remote executor service, hosted sandbox services, SSH host. The operator selects and configures the provider in the admin console and can test it. | P1 (container, remote) · P3 (others) | Switching provider needs no agent change. |
| FR-TOOL-022 | When no sandbox is configured, Code nodes and code tools are unavailable and the UI says why. | P1 | Code node shows a configuration notice. |
| FR-TOOL-030 | **Skills**: reusable instruction packages (instructions, resources, scripts) stored in the file manager as skill spaces, indexed and searchable, attachable to agents so the model can discover and load them on demand. | P3 | An agent loads a skill only when the task needs it. |

---

## 17. Memory (FR-MEM)

A **memory** stores what assistants and agents learn across conversations.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-MEM-001 | Create, configure, list and delete memories: name, avatar, description, embedding model, chat model for extraction, memory types, size limit, sharing scope. | P2 | Settings persist. |
| FR-MEM-002 | **Memory types**: *Raw* (verbatim messages; always on), *Semantic* (stable facts and preferences), *Episodic* (events with time and context), *Procedural* (how-to steps and rules). | P2 | Extraction yields items of each enabled type from a fixture conversation. |
| FR-MEM-003 | Embedding model and memory types are fixed once the memory holds messages; the extraction model can change at any time without re-extraction. | P2 | Attempted change is rejected with an explanation. |
| FR-MEM-004 | **Size limit** (default 5 MiB, maximum 5 MiB per memory unless raised by the operator) with a **forgetting policy** (first-in-first-out) applied when full. | P2 | Oldest items are removed first when the limit is reached. |
| FR-MEM-005 | Extraction settings: temperature (0–1), system prompt, user prompt, with defaults per type. | P2 | Custom prompt changes extraction output. |
| FR-MEM-006 | Messages are written from Message nodes (*save to memory*), Memory-write nodes, and the API; extraction runs in the background. | P2 | Writing returns immediately; extracted items appear later. |
| FR-MEM-007 | Memory search by hybrid retrieval with filters (type, agent, session, user, time range); used by Retrieval nodes and by an Agent's automatic memory context. | P2 | A fact stated in session 1 is recalled in session 2. |
| FR-MEM-008 | Browse, search, edit, disable (forget) and delete individual memory items; view an item's source message. | P2 | Forgotten item is not retrieved. |
| FR-MEM-009 | Memory scoping: items are tagged with user and agent; a memory can be configured to isolate items per end user. | P2 | User A's facts are not recalled for user B when isolation is on. |

---

## 18. Data sources (FR-CON)

A **data source** connects an external system; a **link** binds it to a dataset; **synchronisation** keeps the dataset current.

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-CON-001 | Connector catalogue from connector plugins, each declaring configuration schema, authentication methods and capabilities (incremental sync, deletion detection, permission metadata). | P2 | Installing a connector plugin adds it to the catalogue. |
| FR-CON-002 | Create, test, update, pause, resume and delete data sources; credentials encrypted; OAuth 2.0 authorisation-code flows with token refresh where the system requires it. | P2 | Test reports success or a specific failure. |
| FR-CON-003 | Link a data source to one or more datasets with a schedule (interval or cron, default every 30 minutes) and an initial full load. | P2 | First sync loads all in-scope items. |
| FR-CON-004 | **Incremental sync** using the source's change cursor or modification time; unchanged items are not re-ingested (fingerprint comparison). | P2 | A second sync with no changes ingests nothing. |
| FR-CON-005 | **Prune**: periodically reconcile a full listing of source items and remove documents whose source item no longer exists or is out of scope. | P2 | Deleting a source file removes its document after the next prune. |
| FR-CON-006 | Sync runs are checkpointed and resumable; failures retry with backoff; a failed sync can be resumed manually; a **rebuild** discards state and reloads everything. | P2 | A sync interrupted mid-way resumes without duplicating documents. |
| FR-CON-007 | Sync logs per data source and per link: start, end, status, counts (added, updated, removed, skipped, failed), errors. | P2 | Counts match the changes made in the fixture source. |
| FR-CON-008 | Concurrency: bounded concurrent syncs per worker (default 5) and one active sync per link. | P2 | Two triggers for one link result in one run. |
| FR-CON-009 | Synchronised documents carry source metadata (URL, path, author, modified time, source-specific fields) usable in metadata filters and shown in citations as a link back to the source. | P2 | Citation opens the source URL. |
| FR-CON-010 | First-party connectors, in delivery order — **Tier 1:** S3-compatible storage, Azure Blob Storage, Google Cloud Storage, WebDAV, web sitemap, RSS, generic REST API, SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub. **Tier 2:** Gmail, Outlook, IMAP, Slack, Microsoft Teams, Jira, GitLab, Dropbox, Box, PostgreSQL, MySQL, BigQuery. **Tier 3:** Bitbucket, Azure DevOps, Discord, Asana, Zendesk, Salesforce, Airtable, Zotero, Moodle, Seafile, other object stores. | P2 (Tier 1) · P3 (Tiers 2–3) | Each passes the connector conformance suite against a fake or recorded source. |
| FR-CON-011 | Source permission metadata, when the connector provides it, is recorded on the document and enforced: retrieval, the agentic tools, the MCP server, search apps and the document's routes show a document only to the users and groups its source lets read it, mapped to the platform's users and groups, and to the workspace's owners and admins and the dataset's owner. | P3 | Permission principals are recorded on the document; a member the source does not name finds nothing of the document through any entry point; a permission change at the source removes access after the next sync, without the document being ingested again. |

---

## 19. Chat channels (FR-CH)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-CH-001 | Bind a published assistant or agent to a messaging platform through a **channel**; create, configure, enable, disable and delete channels. | P2 | Message sent on the platform gets the assistant's reply. |
| FR-CH-002 | Channel adapters are plugins. First-party: Microsoft Teams, Slack, Discord, Telegram, WhatsApp (Business Cloud API). Optional: Feishu/Lark, DingTalk, WeCom, LINE, QQ Bot. | P2 (first three) · P3 (rest) | Each passes the channel conformance suite with a simulated platform. |
| FR-CH-003 | Each platform conversation (user, group, thread) maps to its own session so context is kept per conversation. | P2 | Two users in one group do not share history unless configured. |
| FR-CH-004 | Inbound attachments are passed as files to the run; replies render platform-appropriate formatting and split long messages. | P2 | A long answer is delivered as ordered parts. |
| FR-CH-005 | Channel **runtime status** (connected, last event, last error) is visible; failures retry with backoff; outbound messages are rate-limited per platform rules. | P2 | A revoked token shows an error state. |
| FR-CH-006 | Inbound webhooks verify platform signatures; channel secrets are encrypted. | P2 | Unsigned request is rejected. |
| FR-CH-007 | Group behaviour: respond only when mentioned (default) or to all messages. | P2 | Unmentioned message is ignored by default. |

---

## 20. APIs and developer surface (FR-API)

Detailed resource and event contracts are in [05 — API and integration surface](05-api-and-integration-surface.md).

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-API-001 | A versioned REST API under `/api/v1` covers every capability in this document; the web UI uses only this API. | P0 | No UI feature calls a non-public endpoint (enforced by test). |
| FR-API-002 | An OpenAPI 3.1 description is generated from the implementation, published at a stable URL, and checked for breaking changes in CI. | P0 | A breaking change fails the build unless the version is raised. |
| FR-API-003 | Errors use RFC 9457 problem details with a stable machine-readable error code, field-level validation errors and a trace id; HTTP status codes carry their standard meaning. | P0 | Validation failure returns 400 with per-field messages. |
| FR-API-004 | Collections support cursor pagination, filtering, sorting and sparse field selection; writes support idempotency keys; updates support optimistic concurrency with entity tags. | P0 | A repeated POST with the same idempotency key creates one resource. |
| FR-API-005 | Streaming endpoints use server-sent events with typed, versioned events and resumption by last event id. | P0 | A client reconnecting with the last id receives only later events. |
| FR-API-006 | Long-running operations return 202 with an operation resource that reports status, progress and result. | P0 | Polling the operation shows completion. |
| FR-API-010 | **OpenAI-compatible API** at `/openai/v1`: `POST /chat/completions` (streaming and non-streaming) where `model` names an assistant (`assistant/{id}`), an agent (`agent/{id}`) or a configured model; `GET /models`; `POST /embeddings`. Citations and retrieval options are carried in documented extension fields. | P0 (assistant) · P1 (rest) | The official OpenAI client libraries work unchanged against this base URL. |
| FR-API-011 | A **Responses-style** endpoint for agents with tool-call and reasoning items. | P3 | — |
| FR-API-012 | **External retrieval API** compatible with the knowledge-retrieval contract used by third-party LLM application platforms (query, top-k, score threshold, metadata conditions → scored records). | P2 | A third-party platform configured with the endpoint retrieves chunks. |
| FR-API-020 | **MCP server**: the platform exposes retrieval, dataset listing, document listing and chunk reading as Model Context Protocol tools over Streamable HTTP, acting with the caller's identity and permissions. | P2 | An MCP client lists and calls the tools with an API key. |
| FR-API-021 | Published agents can be exposed through the Agent-to-Agent protocol. | P3 | An external agent discovers and calls a published agent. |
| FR-API-030 | A **command-line client** (`prismrag`) for administration and scripting: sign-in, workspaces, providers and models, datasets, documents, ingestion, retrieval, chat, agents, keys; output as table or JSON. | P1 | Every listed area has list/get/create/delete commands with JSON output. |
| FR-API-031 | Typed client libraries generated from the OpenAPI description: a **.NET** library published as a NuGet package, a **TypeScript** library published as an npm package (the web client itself is built on it), and a Python client. | P1 (.NET, TypeScript) · P2 (Python) | Quick-start sample uploads a document and asks a question in ≤ 30 lines in each published library. |
| FR-API-040 | **Outbound webhooks**: subscribe to events (document ingested/failed, sync finished, run finished/failed, feedback given) with signed deliveries and retries. | P2 | Delivery is retried on 5xx and signed with a verifiable signature. |

---

## 21. Administration and operations (FR-ADM)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-ADM-001 | A **platform admin console** (role-gated area of the same application, not a separate service or login): users (list, create, activate/deactivate, reset password, grant/revoke platform admin, delete), workspaces, registration settings. | P1 | A deactivated user cannot sign in. |
| FR-ADM-002 | **System status**: health of each dependency (database, search store, object storage, queue, cache), running hosts and roles with version and heartbeat, queue depths, active jobs. | P1 | Stopping a worker shows it as missing within 30 seconds. |
| FR-ADM-003 | **Runtime settings** editable without restart: log level, feature flags, concurrency limits, default limits and quotas, registration on/off. | P1 | Changing log level takes effect within 10 seconds on all hosts. |
| FR-ADM-004 | **Sandbox configuration**: choose provider, edit its settings from the provider's schema, test the connection. | P1 | Test executes a trivial script. |
| FR-ADM-005 | **Plugin inventory**: installed plugins with version, kind, capabilities, health and configuration status. | P1 | A misconfigured plugin shows the validation error. |
| FR-ADM-006 | **Usage reporting** per workspace, user, feature and model: tokens, calls, documents, pages, storage; daily granularity; CSV export. | P1 | Totals reconcile with recorded model calls. |
| FR-ADM-007 | **Quotas** per workspace: storage, documents, pages per month, tokens per month, concurrent runs; soft warning and hard stop thresholds. | P2 | A hard-stopped workspace gets a quota error on new work. |
| FR-ADM-008 | **Audit log** viewer with filter and export (FR-ID-040). | P1 | Export contains every record in the selected range. |
| FR-ADM-009 | **Tracing integration**: telemetry is emitted through OpenTelemetry to any OTLP backend; a workspace can additionally forward its own model traces to its own LLM-observability endpoint. | P1 | A chat turn appears as one trace spanning retrieval and generation. |
| FR-ADM-010 | **Backup and restore** procedures for database, object storage and search store are documented and exercised; the search store can be rebuilt from the database and object storage. | P1 | Restore drill on the reference dataset reproduces identical retrieval results. |
| FR-ADM-011 | **Upgrades**: schema migrations are a distinct, explicit step with a version check; hosts refuse to start against a newer or incompatible schema; zero-downtime upgrade within a minor version. | P1 | Starting an old build against a new schema fails with a clear message. |
| FR-ADM-012 | Data retention settings for conversations, run history, logs and audit records, with scheduled purging. | P2 | Records older than the period are purged. |
| FR-ADM-013 | Interface available in English at MVP, with a localisation framework and at least four further languages by GA; right-to-left layout supported. | P0 (English) · P1 (framework and languages) | Switching language changes all UI strings with no missing keys. |

---

## 22. Extensibility (FR-EXT)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-EXT-001 | Every external dependency and every content-processing step is reached through a published contract (a **port**) implemented by **plugins**. Ports: chat, embedding, rerank, speech-to-text, text-to-speech and OCR model providers; search store; relational database provider; object storage; job queue and event bus; cache and distributed lock; document parser; layout analyser; chunker; enricher; knowledge compiler; retrieval step and fusion strategy; text analyser; data-source connector; chat channel; code sandbox; web search; agent tool; workflow node; workflow host; secret store; usage sink; authentication provider. | P0 (ports used by MVP) · P1 (rest) | Each port has documentation, a reference implementation and a conformance suite. |
| FR-EXT-002 | Plugins are selected and configured by configuration, validated at start-up, and reported in the plugin inventory. A missing or invalid required plugin stops start-up with a precise message. | P0 | Misconfiguration fails fast and names the setting. |
| FR-EXT-003 | Plugins declare **capabilities**; the platform adapts to them (for example, performing fusion itself when the search store cannot) rather than testing for specific products. | P0 | A store without server-side fusion returns the same ranking as one with it, on the conformance fixtures. |
| FR-EXT-004 | A **plugin SDK** package with contracts, base classes, a project template and the conformance test kit lets third parties build plugins without access to platform source. | P1 | A sample third-party plugin builds against the SDK and passes its suite. |
| FR-EXT-005 | Plugins can be compiled in, or loaded from a plugins directory at start-up when the operator enables it; dynamically loaded plugins must be on an operator allow-list. | P1 | A plugin not on the allow-list is not loaded. |
| FR-EXT-006 | Out-of-process extension points need no plugin code: MCP servers for tools, OpenAI-compatible endpoints for models, the remote parser protocol, the remote sandbox protocol, and webhooks. | P1 | A model behind an OpenAI-compatible endpoint is usable with configuration only. |
| FR-EXT-007 | Contracts are versioned; a host states the contract versions it supports and refuses incompatible plugins. | P1 | A plugin built for an unsupported contract version is rejected with a clear message. |
| FR-EXT-008 | Swapping a provider for one with equivalent capabilities requires configuration change and, for stores, a documented data move; it requires no application code change. | P0 | The end-to-end suite passes unchanged on each supported search store. |
| FR-EXT-009 | The engine that hosts workflow runs — agent runs, ingestion runs and compilation runs — is a port, the **workflow host**. The built-in host needs nothing but PostgreSQL. Another host is selected by configuration; runs, their public events, suspension, resumption, cancellation and recovery behave the same on every host. | P0 | The workflow-host conformance suite passes on the built-in host, and the run tests of the platform pass unchanged on every shipped host. |
| FR-EXT-010 | **Prism Workflow** can be selected as the workflow host. Its instance, event, approval and audit records are kept in the platform's PostgreSQL database under the same workspace isolation as every other record. A run started through the platform is visible, by its run id, through Prism Workflow's own instance interface, so that one operations surface shows the workflows of both products. | P1 | With Prism Workflow selected, the workflow-host conformance suite and the agent journey J3 pass; a run is found through Prism Workflow's instance interface; no record of one workspace is readable from another. |

---

## 23. Migration toolkit (FR-MIG)

| ID | Requirement | Pri | Acceptance |
|---|---|---|---|
| FR-MIG-001 | An offline **import tool** reads an exported deployment of the reference implementation (users, workspaces, model configuration without secrets, datasets, documents with original files, chat assistants, agent definitions) and creates the equivalent Prism-RAG resources; documents are re-ingested rather than converted. | P3 | Imported dataset answers the fixture questions after re-ingestion. |
| FR-MIG-002 | Agent definitions are converted on a best-effort basis with a report of nodes and tools that could not be mapped. | P3 | Report lists every unmapped element. |
| FR-MIG-003 | The import is repeatable and idempotent. | P3 | Running it twice creates no duplicates. |
