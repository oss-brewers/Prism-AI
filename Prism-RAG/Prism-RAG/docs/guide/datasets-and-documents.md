# Datasets and documents

**Level:** Beginner → Advanced · **Status:** Datasets are available through the API (WP-3.1); upload, the document lifecycle, ingestion runs and their UI and CLI arrive with the rest of Phase 3, WP-3.1, 3.2, 3.10, 3.12 and 3.13 (release R1); metadata management, document overrides and the embedding-model change are available through the API (WP-5.11, R2); the file manager, URL import, the metadata page and the full settings page are available (WP-5.12, R2); re-embedding is available through the API and the CLI (WP-5.13, R2); tag sets with WP-7.10 (R4); data-source links with WP-8.2 (R4). Nothing on this page can be used yet.

## In short

A **dataset** is a collection of documents that are processed the same way and searched together, for example "Product manuals" or "HR policies". You create a dataset, drop files into it, and Prism-RAG reads each file, cuts it into small passages, and indexes them so they can be found later. Every document shows live progress while this happens, and you can stop, retry or re-run it. A re-run never leaves a document half-searchable: the old version stays in use until the new one is complete.

## Key ideas

| Idea | What it means |
|---|---|
| **Dataset** | A collection of documents processed with one configuration and searched with one embedding model. It belongs to a workspace and has a [sharing scope](workspaces-and-accounts.md#key-ideas). |
| **Document** | One source file inside a dataset. |
| **Ingestion** | Turning a document into searchable chunks: **Parse → Chunk → Enrich → (Compile) → Embed → Index**. See [Ingestion pipeline](../architecture/ingestion-pipeline.md). |
| **Chunk** | A passage of a document, small enough to hand to a model, which search returns. See [Parsing and chunking](parsing-and-chunking.md). |
| **Parsing mode** | How a dataset's documents are processed: a built-in **template** (General, Q&A, Table, …) or a published version of a custom **pipeline**. |
| **Embedding model** | The model that turns chunks into vectors for semantic search. One per dataset, chosen at creation. See [Model providers](model-providers.md). |
| **Ingestion run** | One attempt to ingest one document, with its stages, timings, counts and messages. |
| **Generation** | One complete indexed version of a document. A re-parse builds a new generation beside the old one and switches to it in one step. |
| **File manager** | A workspace-level store of folders and files, independent of datasets, so one file can feed several datasets. |

## Datasets

### Creating a dataset (the API is available, WP-3.1; the page and the CLI arrive with WP-3.13)

Editors and above create datasets with `POST /api/v1/datasets` (and, with WP-3.13, from **Datasets → New** or `prismrag dataset create`). The basic settings (FR-DS-002):

| Setting | Rule or default |
|---|---|
| Name | Up to 128 characters, unique per owner (case-insensitive); a duplicate is rejected with a field error |
| Description, avatar | A description of up to 2,000 characters; the avatar (up to 4 MB) arrives with stored files, WP-3.2 |
| Primary language | A language tag such as `en` or `pt-BR`, `en` by default; used for text analysis |
| Sharing scope | Private or Workspace |
| Embedding model | The workspace default when you choose none; its dimensions are captured at creation |
| Retrieval priority | 0 to 100, default 0; added to this dataset's scores when several datasets are searched together |
| Parsing mode | A built-in template (`general` by default; `general` and `one` ingest in release R1) with its parser, chunker and indexer settings, or a pinned custom pipeline version |

The parsing settings start from the template's defaults: chunks of **512** tokens (64 to 8,192) with **0 %** overlap (up to 50 %), split at a new line and at sentence ends, a filename weight of **0.1** (0 to 1) and the processed text embedded. A setting given replaces the default; choosing another template starts again from its defaults.

A dataset is answered with an `ETag`; a change (`PATCH`) carries it in `If-Match`, and a dataset changed by someone else meanwhile answers 412. Its sharing scope is changed by its owner or by the workspace's owners and admins; an editor may edit a shared dataset but not share or unshare it. A private dataset does not exist for anyone but its owner.

### The dataset overview (counts available, WP-3.1; the rest with documents)

Each dataset shows its document count, chunk count, token count, total size (`GET /api/v1/datasets/{id}/stats`), its last update, and, once documents arrive with WP-3.2 and WP-3.10, a summary of ingestion states (FR-DS-008). The list (`GET /api/v1/datasets`) shows a member their own datasets and those shared with the workspace; it takes `search` (part of a name, ignoring case), `sort` (`name`, `createdAt`, `updatedAt`, `-` for descending; newest first by default), `limit`, `cursor` and `includeTotal`.

### Changing the configuration

- **Parsing configuration** changes affect only documents parsed afterwards. To bring existing documents in line, use **Apply to existing documents**, which re-parses selected or all documents (FR-DS-007). The UI warns first if documents have manual chunk edits, and says how many.
- **Pinned pipelines**: a dataset that uses a custom pipeline is pinned to one published version; publishing a newer version does not change the dataset until you select it (FR-DS-006, WP-6.13, R3).
- **Embedding model**: free to change while the dataset has no chunks. Once it has chunks, a change is accepted only after a **compatibility check** on a sample of stored vectors: identical dimensions and a mean cosine similarity of at least **0.90** against re-embedded samples. Otherwise the change is refused and the previous model is kept. A change never re-embeds automatically (FR-DS-003). Available through the API (WP-5.11): `POST /api/v1/datasets/{id}/embedding-model:check` with `{ "model": "…" }` answers whether the model is compatible, the chunks it sampled (up to 32), both widths, the mean similarity and why; a `PATCH` of the dataset to a model that fails the check is refused with `dataset.embedding_model_locked` (409).
- **Re-embed**: an explicit operation rebuilds every vector with a new model as a background job with progress (FR-DS-004). Available (WP-5.13): `POST /api/v1/datasets/{id}/reembed` with `{ "model": "…" }`, or `prismrag dataset reembed <dataset> --model <model> --wait`, answers `202` with the operation to follow at `/api/v1/operations/{id}`. It embeds the chunks of each document's active generation, with their manual changes, while search keeps using the old vectors; then the dataset's model and its documents switch in one transaction, and the old vectors are removed. Meanwhile the dataset's documents are not parsed (`ingestion.reembedding`, 409), and a dataset with a document being parsed is not re-embedded (`ingestion.dataset_busy`). A re-embedding that failed changes nothing search sees: ask again with the same model to carry it on.

### Deleting a dataset

Deletion removes the dataset's documents, chunks, vectors, artifacts and stored files (a file shared with another document or the file manager stays), as a background job that is safe to retry. Afterwards no chunk or stored file of it remains (FR-DS-009). The dataset is gone from every list and route at once; a worker that serves the queue `ingestion` purges its index records and then its row (available, WP-3.1), and its documents and files with WP-3.2.

## Documents

### Adding documents (upload available through the API, WP-3.2)

| Path | How | Arrives with |
|---|---|---|
| **Upload** | `POST /api/v1/datasets/{id}/documents` with a `multipart/form-data` body of up to 32 files of up to 1 GiB each, each streamed to storage as it arrives; `?autoParse=true` asks for them to be parsed at once. With WP-3.13, drag and drop onto the dataset's **Documents** page; large files use a resumable upload | WP-3.2, WP-3.13 (R1) |
| **Link workspace files** | From the file manager, link files to one or more datasets; each link creates a document sharing one stored copy | WP-5.12 (R2) |
| **From a URL** | The URL is fetched (protected against server-side request forgery, with size and type limits) and stored | WP-5.12 (R2) |
| **From a data source** | Synchronised from a connector | WP-8.1 (R4); see [Data sources and channels](data-sources-and-channels.md) |

Each path yields a document in state **Pending**. Parsing starts when you choose **Parse** on one or many documents, or automatically on upload when enabled (FR-ING-003).

Upload limits (FR-FILE-002): at most **1 GiB** per file and **32 files** per request by default, and a list of allowed extensions, all configurable. An oversized upload is refused early with `413`. Uploads stream to storage while being hashed, so memory stays bounded; identical bytes uploaded twice in a workspace are stored once (content-addressed by SHA-256). The file type is detected from the file's content, with the extension as fallback; a disallowed type is refused.

Each file's type is told from its content, its name deciding only between kinds of one container (a ZIP is a Word, Excel or PowerPoint file by its extension) or of text (Markdown, CSV, HTML): a file whose name says otherwise is stored as what it is, and a program is refused whatever it is called. Identical content is stored once per workspace: uploading the same bytes again shares the stored file. An upload is one change: a file that is refused leaves none of the request's documents behind.

| Setting | Default | Meaning |
|---|---|---|
| `PrismRag:Knowledge:Uploads:MaxFileBytes` | 1 GiB | The largest file; a larger one is refused with 413 `upload.too_large` as soon as it passes the limit |
| `PrismRag:Knowledge:Uploads:MaxFilesPerRequest` | 32 | The most files a request may hold (`upload.too_many_files`) |
| `PrismRag:Knowledge:Uploads:AllowedExtensions` | empty: every type the platform recognises | Extensions with their dot, such as `.pdf`; another is refused (`upload.type_not_allowed`) |
| `PrismRag:Knowledge:Blobs:GracePeriod` | 24 hours | How long a stored file nothing refers to is kept before the scheduler removes it |

A large file can be sent in parts, so that a dropped connection costs only the part it cut off:

1. `POST /api/v1/datasets/{id}/uploads` with `{ "fileName": "report.pdf", "size": 734003200 }` opens a session (the type and the size are checked at once) and answers its `id`, the largest part (`maxPartBytes`, 64 MiB) and when it expires (24 hours).
2. `PUT …/uploads/{uploadId}/parts/{number}`, with the part's bytes as the body, for numbers from 1, in any order; a part sent again replaces the one before. `GET …/uploads/{uploadId}` lists the parts received, so a client that restarts knows which to send.
3. `POST …/uploads/{uploadId}/complete` with `{ "sha256": "…", "autoParse": false }` reads the parts in order into one document, as an upload would; it is refused with `upload.hash_mismatch` when the content does not have the hash given, and with `upload.part_invalid` when a number is missing. `DELETE …/uploads/{uploadId}` gives the upload up.

A session neither completed nor given up is removed with its parts by the scheduler once it expires.

A document is read with `GET /api/v1/datasets/{id}/documents/{docId}` and listed with `GET …/documents` (`status`, `search`, `sort` by `name`, `createdAt` or `sizeBytes`, paging); its original is downloaded from `…/content`, as an attachment, whole or one range of bytes.

### The document lifecycle

```mermaid
stateDiagram-v2
    [*] --> Pending: added
    Pending --> Queued: parse
    Queued --> Running: a worker picks it up
    Running --> Succeeded: new version active
    Running --> Failed: a stage failed after retries
    Running --> Cancelled: cancel
    Queued --> Cancelled: cancel
    Failed --> Queued: retry (resumes at the failed stage)
    Running --> Queued: worker lost; another resumes it
```

- **Running** shows the current stage, a percentage, counts (pages, chunks, tokens) and readable messages, pushed to the page within 2 seconds of a change (FR-ING-010).
- **Cancel** a queued or running document; it takes effect within **10 seconds** and the previous indexed version, if any, stays searchable (FR-ING-004).
- **Retry**: a failed stage is retried automatically with backoff (3 attempts by default). A manual retry resumes from the last completed stage rather than starting again (FR-ING-006). A permanent failure (corrupt file, unsupported content, a parser that crashed twice) fails the run with a message naming the stage, without retries.
- **Re-parse** replaces a document's chunks **atomically**: the new version becomes searchable in one step and the old one is removed afterwards. Search never sees a partial or empty document (FR-ING-005).
- Re-running a document whose content and configuration did not change reuses the cached parse results and embeddings, so it makes no embedding calls (FR-ING-012).
- Every transition is recorded; an illegal one is impossible (FR-ING-002).

### Other document actions

| Action | Behaviour | Requirement |
|---|---|---|
| Enable / disable | A disabled document stays indexed but is excluded from retrieval | FR-ING-007 |
| Rename, delete | Delete removes its chunks and artifacts and its reference to the stored file, and cancels an active run (with WP-3.10). Available: `PATCH`, `DELETE /api/v1/datasets/{id}/documents/{docId}`, and `POST …/documents:batch` with `enable`, `disable` or `delete` for up to 500 documents | FR-ING-009 |
| Download | Returns the identical original bytes | FR-ING-009 |
| View and edit metadata | See [Metadata](#metadata) | FR-ING-009 |
| Bulk actions | Parse, cancel, enable, disable, delete over a selection | FR-ING-003 |
| Per-document overrides | Parsing settings and page ranges that apply to that document only, from its next parse on. Available: `PATCH …/documents/{docId}` with `overrides` (`pageRanges`, `ocr`, `vision`, `speechModel`, `parserId`); each one given replaces the dataset's, and `"overrides": {}` clears them (WP-5.11) | FR-ING-008 |
| Thumbnail | The first page or slide, available before parsing finishes (WP-5.5, R2) | FR-PARSE-032 |

### Watching ingestion

- **Dataset ingestion log**: one entry per run with status, duration, stage timings, counts and error, with drill-down to each stage's messages, filtered by status and date. Kept **30 days** by default (FR-DS-014). A failed run shows the failing stage and its error.
- **Workspace task list**: all queued and running work in the workspace, with bulk stop and remove (FR-ING-011).
- **Live stream**: `GET /datasets/{id}/events` (server-sent events) pushes progress to the UI and to programs.

### Limits and fairness

| Control | Default | Requirement |
|---|---|---|
| Maximum pages per run | No cap | FR-ING-013 |
| Embedded images per run | 1,024 | FR-ING-013 |
| Bytes per image | 32 MiB | FR-ING-013 |
| Image bytes per run | 1 GiB | FR-ING-013 |
| Parallel ingestion jobs per worker | 1 (`Concurrency:ingestion`) | FR-ING-014 |
| Parallel pages per process (layout analysis) | 2 | FR-ING-014 |

Exceeding an image or size budget skips the excess with a warning instead of failing the run. Workers serve workspaces round-robin, so one busy workspace cannot starve the others.

## File manager

*Available — WP-5.12 (release R2): the **Files** page, and `/api/v1/files` and `/api/v1/folders`.*

A workspace-level store of folders and files (FR-FILE-001…007). Every member reads, downloads and previews files; editors and above upload, import, rename, move, delete and link them, and a link also needs the right to edit the dataset it adds a document to.

- Create folders; upload files by drag-and-drop, multi-select or whole folders (the tree is kept); rename, move, download, delete.
- Batch move and batch delete, breadcrumbs, search by name.
- **Link to datasets**: link one or more files to one or more datasets; each link creates a document in the target dataset, and all share one stored copy.
- In-browser **preview** of PDF, images, text, Markdown, HTML (sanitised), Office documents (converted), audio and video. HTML, Office, e-book and mail files are converted once, through the parsers, to a page of their text in which nothing runs; the page is kept, so a second preview is immediate.
- **Import a URL** (FR-ING-001): `POST /api/v1/files:import` with `url`, and optionally `folderId` and `datasetIds`, fetches the page or file and keeps it as a file, linked to the datasets named. The fetch reaches only public addresses: a private, loopback, link-local or cloud-metadata address is refused, also after a redirect; the response must be within the upload limits of size and type. An operator allows a private host with `PrismRag:Knowledge:UrlImport:AllowedHosts`.
- Folder names and file names are unique in their folder whatever their case; an upload of a name that is taken gets a number, such as `report (2).pdf`.
- Deleting a file unlinks and deletes its documents; the stored bytes are removed only when nothing references them any more.
- An optional **malware-scanning hook** quarantines and reports a flagged upload before it becomes available (FR-FILE-008, WP-9.10, R3).

## Metadata

*Available — WP-5.11 and WP-5.12 (release R2): a dataset's **Metadata** page, and the API.*

Documents carry **metadata**: named fields such as `author` or `year` that you can filter searches by (see [Retrieval and search](retrieval-and-search.md#metadata-filters)).

- **Metadata management** (FR-DS-011): view the union of fields across a dataset's documents with value counts; add, rename and delete fields; edit values per document or in bulk. A bulk change updates the selected documents and their chunk filters.
  - `GET /api/v1/datasets/{id}/metadata`: every field, configured or held by a document, with its type, the documents that have it and its 50 most frequent values.
  - `PATCH /api/v1/datasets/{id}/metadata` with `documentIds` (up to 500), `set` (values by field) and `remove` (fields): the documents and the chunks of their active generations change at once; a chunk's own value of a field, such as a table row's, is kept for the fields not named.
  - `POST /api/v1/datasets/{id}/metadata/fields` adds a field the enrichment generates; `PATCH …/fields/{name}` renames it (every value moves) or changes its type, description and allowed values; `DELETE …/fields/{name}` removes it and every value. The built-in fields keep their names.
  - A document's metadata is what its parse generated (the values every chunk carries alike) merged over what it had: a re-parse replaces the generated fields' values and keeps the others.
- **Auto-metadata** (FR-DS-012): configure fields a model fills from each document (name, description, type, allowed values), plus the built-in fields `file_name` and `update_time`. See [Enrichment](enrichment-and-knowledge-compilation.md#metadata-extraction).
- Documents synchronised from a data source carry source metadata (URL, path, author, modified time) and link back to the source in citations (FR-CON-009).

## Tag sets

*Built — WP-7.10 (release R4), through the API.*

A dataset can be designated as a **tag set**: `PUT /datasets/{id}/tag-source` with `{"enabled": true}` (its `isTagSource` then says so). Its tagged chunks are the examples other datasets are tagged from: a dataset names it in its enrichment settings, `autoTags: {"tagSource": "<dataset id>", "count": 3}` (1 to 10 tags a chunk; see [auto-tags](enrichment-and-knowledge-compilation.md#auto-tags)). The tags are managed on the tag set, across it and every dataset that names it (FR-DS-010):

- `GET /datasets/{id}/tags` lists them with the number of chunks that carry each, the most used first (at most 500).
- `POST /datasets/{id}/tags:rename` with `{"from": "billing", "to": "payments"}` renames a tag in every chunk that carries it.
- `POST /datasets/{id}/tags:merge` with `{"tags": ["shipping", "delivery"], "into": "logistics"}` makes several tags one; a chunk's weight of the new tag is the sum of theirs.
- `DELETE /datasets/{id}/tags/{tag}` removes a tag from every chunk.

Each change answers with the number of chunks it changed. It applies to the index at once and to the tags a person gave a chunk by hand, so a document parsed again keeps it. Listing needs read access to the tag set; changing it needs edit access.

## Reference

### The API (available in part; the shape of the rest from the work packages)

| Route | Purpose | Work package |
|---|---|---|
| `GET`, `POST /datasets`; `GET`, `PATCH` (with `If-Match`), `DELETE /datasets/{id}`; `GET /datasets/{id}/stats` | Datasets (available); errors `dataset.not_found` (404), `dataset.name_taken` and `dataset.invalid` (400, by field), `dataset.template_unknown` (400), `dataset.embedding_model_locked` (409), and `model.not_configured` (422) when the workspace has no default embedding model | WP-3.1 |
| `GET`, `POST /datasets/{id}/documents` (multipart); `/datasets/{id}/uploads` (resumable) | List and upload (available) | WP-3.2 |
| `GET`, `PATCH`, `DELETE /datasets/{id}/documents/{docId}`; `…/content`; `…/thumbnail` | One document; download (with range support) (available); the thumbnail arrives with WP-5.5 | WP-3.2, WP-5.5 |
| `POST /datasets/{id}/documents:batch` | Bulk enable, disable, delete (available) | WP-3.2 |
| `POST /datasets/{id}/documents:parse`, `:cancel`, `:retry` | Ingestion control | WP-3.10 |
| `GET /datasets/{id}/ingestion-runs`, `GET /ingestion-runs/{id}`, `GET /ingestion-runs` | Ingestion log, run detail, workspace task list | WP-3.10 |
| `GET /datasets/{id}/events` | Progress stream (SSE) | WP-3.10 |
| `GET /datasets/{id}/documents/{docId}/chunks` | Chunks in reading order | WP-3.13 |
| `GET /datasets/{id}/documents/{docId}/chunks` with `available`; `POST …/chunks`; `PATCH`, `DELETE …/chunks/{chunkId}`; `POST …/chunks:batch`; `GET …/edits`; `GET …/parsed` | Chunk editing, the count of manual edits, and the parsed view (available) | WP-5.11 |
| `GET`, `PATCH /datasets/{id}/metadata`; `POST`, `PATCH`, `DELETE /datasets/{id}/metadata/fields[/{name}]`; `POST /datasets/{id}/embedding-model:check` | Metadata; embedding compatibility check (available) | WP-5.11 |
| `GET`, `POST /files` (list, search, upload); `GET`, `PATCH`, `DELETE /files/{id}`; `…/content`; `…/preview`; `POST /files:import`, `:move`, `:delete`, `:link`; `POST /folders`; `PATCH`, `DELETE /folders/{id}` | File manager (available) | WP-5.12 |
| `GET /datasets/{id}/edits` | The manual chunk changes of the dataset's documents, which applying its settings drops (available) | WP-5.12 |
| `PUT /datasets/{id}/tag-source`; `GET /datasets/{id}/tags`; `POST /datasets/{id}/tags:rename`, `tags:merge`; `DELETE /datasets/{id}/tags/{tag}` | Tag sets (available) | WP-7.10 |

### Designed CLI (WP-3.13)

`prismrag dataset list|create|get|update|delete|stats`, `prismrag document list|upload|parse|cancel|status|delete|download` (`document upload --wait` follows progress to completion), `prismrag chunk list`.

### Retention and deletion

- Upload sessions keep their temporary parts for 24 hours.
- Stored bytes are reference-counted; at zero they are deleted after a grace period.
- Ingestion log retention: 30 days by default, with a per-workspace override.

### Open points

- The configuration keys for the upload limits (file size, files per request, allowed extensions) and the ingestion run limits are not named in the design.
- Dataset versions (commit, diff, read as of a commit; FR-DS-013, P3) are unscheduled.

## Related

- [Parsing and chunking](parsing-and-chunking.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Retrieval and search](retrieval-and-search.md) · [Ingestion pipeline](../architecture/ingestion-pipeline.md) · [Domain and data](../architecture/domain-and-data.md)
- Requirements: [FR-DS](../../../product/02-functional-requirements.md#3-datasets-fr-ds), [FR-FILE](../../../product/02-functional-requirements.md#4-file-manager-fr-file), [FR-ING](../../../product/02-functional-requirements.md#5-documents-and-ingestion-fr-ing)
- Design: [ingestion run model](../../../design/05-ingestion-and-document-intelligence.md#2-run-model), [limits and failure handling](../../../design/05-ingestion-and-document-intelligence.md#12-limits-and-failure-handling)
- Work packages: [Phase 3](../../../implementation/04-phase-3-knowledge-and-ingestion.md); WP-5.11 to 5.13 in [Phase 5](../../../implementation/06-phase-5-document-intelligence.md)
