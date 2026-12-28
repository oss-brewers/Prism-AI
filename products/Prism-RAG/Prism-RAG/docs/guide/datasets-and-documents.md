# Datasets and documents

**Level:** Beginner → Advanced · **Status:** Built: datasets, uploads (multipart and resumable), the document lifecycle, ingestion runs and their events, chunk editing, metadata, the file store, URL import, tag sets, re-embedding, and template pins in place of parsing modes (C4.4; the conversion of datasets' `parsing_mode` to pins is C7.1's). Component tests that need PostgreSQL wait for Docker

## In short

A **dataset** is a collection of documents that are processed the same way and searched together, for example "Product manuals" or "HR policies". You create a dataset, drop files into it, and Prism-RAG reads each file, cuts it into small passages, and indexes them so they can be found later. Every document reports live progress while this happens, and you can stop, retry or re-run it. A re-run never leaves a document half-searchable: the old version stays in use until the new one is complete.

## Key ideas

| Idea | What it means |
|---|---|
| **Dataset** | A collection of documents ingested under the dataset's template pins and searched with one embedding model. It belongs to a tenant, is owned by the subject who made it, and is private or shared with the tenant; grants give it to subjects and groups ([Access and API keys](access-and-api-keys.md)). |
| **Document** | One source file inside a dataset. |
| **Ingestion** | Turning a document into searchable chunks: **Parse → Chunk → Enrich → Extract → (Compile) → Embed → Index**, each stage configured by the document's ingestion template. See [Ingestion pipeline](../architecture/ingestion-pipeline.md). |
| **Chunk** | A passage of a document, small enough to hand to a model, which search returns. See [Parsing and chunking](parsing-and-chunking.md). |
| **Ingestion templates** | The ordered list of ingestion templates a dataset pins; each document takes the first whose `match` accepts it. `builtin/general` unless others are pinned ([Templates and skills](templates-and-skills.md)). |
| **Embedding model** | The model that turns chunks into vectors for semantic search, through Prism Gateway. One per dataset, chosen at creation. See [Models through Prism Gateway](models-through-prism-gateway.md). |
| **Ingestion run** | One attempt to ingest one document, with its stages, timings, counts and messages. |
| **Generation** | One complete indexed version of a document. A re-parse builds a new generation beside the old one and switches to it in one step. |
| **File store** | A tenant-level store of folders and files, independent of datasets, so one file can feed several datasets. |

## Datasets

### Creating a dataset

A caller with `rag.knowledge.create` creates a dataset with `POST /rag/v1/datasets`, or `prism-rag dataset create`. The basic settings:

| Setting | Rule or default |
|---|---|
| Name | Up to 128 characters, unique per owner (case-insensitive); a duplicate is rejected with a field error |
| Description | Up to 2,000 characters |
| Primary language | A language tag such as `en` or `pt-BR`, `en` by default; used for text analysis |
| Sharing scope | `private` (the default), or shared with the tenant (`workspace` on the wire) |
| Embedding model | A model target; the tenant's default embedding model in Prism Gateway when you name none (`model.not_configured`, 422, when there is none). Its dimensions are captured at creation |
| Retrieval priority | 0 to 100, default 0; added to this dataset's scores when several datasets are searched together |
| Template | A built-in ingestion template (`general` by default) with changes to its parser, chunker and indexer settings; after creation, `PUT /rag/v1/datasets/{id}/templates` pins any list of templates |

The parsing settings start from the template's defaults: chunks of **512** tokens (64 to 8,192) with **0 %** overlap (up to 50 %), split at a new line and at sentence ends, a filename weight of **0.1** (0 to 1) and the processed text embedded. A setting given replaces the default; choosing another template starts again from its defaults.

A dataset is answered with an `ETag`; a change (`PATCH`) carries it in `If-Match`, and a dataset changed by someone else meanwhile answers 412. Its sharing scope is changed by its owner, or by a caller with `rag.knowledge.write`; a grantee with the editor role may edit it but not share it. A private dataset does not exist for anyone but its owner, its grantees and callers with a tenant-wide read permission.

### The dataset overview

Each dataset shows its document count, chunk count, token count, total size (`GET /rag/v1/datasets/{id}/stats`), its last update, and a summary of ingestion states. The list (`GET /rag/v1/datasets`) shows a caller the datasets they may read; it takes `search` (part of a name, ignoring case), `sort` (`name`, `createdAt`, `updatedAt`, `-` for descending; newest first by default), `limit`, `cursor` and `includeTotal`.

### Changing the configuration

- **Template pins** change only documents ingested afterwards. `POST /rag/v1/datasets/{id}/documents:reapply` ingests again the documents whose configuration changed (`dryRun` counts them first); `GET /rag/v1/datasets/{id}/edits` says how many documents have chunks changed by hand, which a re-parse of a changed configuration drops.
- **Pinned versions**: a pin names one published version of a template; publishing a newer version does not change the dataset until it is pinned.
- **Embedding model**: free to change while the dataset has no chunks. Once it has chunks, a change is accepted only after a **compatibility check** on a sample of stored vectors: identical dimensions and a mean cosine similarity of at least **0.90** against re-embedded samples. Otherwise the change is refused and the previous model is kept. A change never re-embeds automatically. Available through the API: `POST /rag/v1/datasets/{id}/embedding-model:check` with `{ "model": "…" }` answers whether the model is compatible, the chunks it sampled (up to 32), both widths, the mean similarity and why; a `PATCH` of the dataset to a model that fails the check is refused with `dataset.embedding_model_locked` (409).
- **Re-embed**: an explicit operation rebuilds every vector with a new model as a background job with progress. Available: `POST /rag/v1/datasets/{id}/reembed` with `{ "model": "…" }`, or `prism-rag dataset reembed <dataset> --model <model> --wait`, answers `202` with the operation to follow at `/rag/v1/operations/{id}`. It embeds the chunks of each document's active generation, with their manual changes, while search keeps using the old vectors; then the dataset's model and its documents switch in one transaction, and the old vectors are removed. Meanwhile the dataset's documents are not parsed (`ingestion.reembedding`, 409), and a dataset with a document being parsed is not re-embedded (`ingestion.dataset_busy`). A re-embedding that failed changes nothing search sees: ask again with the same model to carry it on.

### Deleting a dataset

Deletion removes the dataset's documents, chunks, vectors, artifacts and stored files (a file shared with another document or the file manager stays), as a background job that is safe to retry. Afterwards no chunk or stored file of it remains. The dataset is gone from every list and route at once; a worker that serves the queue `ingestion` purges its index records, its documents and files, and then its row.

## Documents

### Adding documents

| Path | How |
|---|---|
| **Upload** | `POST /rag/v1/datasets/{id}/documents` with a `multipart/form-data` body of up to 32 files of up to 1 GiB each, each streamed to storage as it arrives; `?autoParse=true` asks for them to be parsed at once. Large files use a resumable upload (below) |
| **Link stored files** | From the file store, link files to one or more datasets; each link creates a document sharing one stored copy |
| **From a URL** | The URL is fetched (protected against server-side request forgery, with size and type limits) and stored |
| **From a data source** | Synchronised from a connector; see [Data sources](data-sources.md) |

Each path yields a document in state **Pending**. Parsing starts when you choose **Parse** on one or many documents, or automatically on upload when enabled.

Upload limits: at most **1 GiB** per file and **32 files** per request by default, and a list of allowed extensions, all configurable. An oversized upload is refused early with `413`. Uploads stream to storage while being hashed, so memory stays bounded; identical bytes uploaded twice in a tenant are stored once (content-addressed by SHA-256). The file type is detected from the file's content, with the extension as fallback; a disallowed type is refused.

Each file's type is told from its content, its name deciding only between kinds of one container (a ZIP is a Word, Excel or PowerPoint file by its extension) or of text (Markdown, CSV, HTML): a file whose name says otherwise is stored as what it is, and a program is refused whatever it is called. Identical content is stored once per tenant: uploading the same bytes again shares the stored file. An upload is one change: a file that is refused leaves none of the request's documents behind.

| Setting | Default | Meaning |
|---|---|---|
| `Prism:Rag:Knowledge:Uploads:MaxFileBytes` | 1 GiB | The largest file; a larger one is refused with 413 `upload.too_large` as soon as it passes the limit |
| `Prism:Rag:Knowledge:Uploads:MaxFilesPerRequest` | 32 | The most files a request may hold (`upload.too_many_files`) |
| `Prism:Rag:Knowledge:Uploads:AllowedExtensions` | empty: every type the platform recognises | Extensions with their dot, such as `.pdf`; another is refused (`upload.type_not_allowed`) |
| `Prism:Rag:Knowledge:Blobs:GracePeriod` | 24 hours | How long a stored file nothing refers to is kept before the scheduler removes it |

A large file can be sent in parts, so that a dropped connection costs only the part it cut off:

1. `POST /rag/v1/datasets/{id}/uploads` with `{ "fileName": "report.pdf", "size": 734003200 }` opens a session (the type and the size are checked at once) and answers its `id`, the largest part (`maxPartBytes`, 64 MiB) and when it expires (24 hours).
2. `PUT …/uploads/{uploadId}/parts/{number}`, with the part's bytes as the body, for numbers from 1, in any order; a part sent again replaces the one before. `GET …/uploads/{uploadId}` lists the parts received, so a client that restarts knows which to send.
3. `POST …/uploads/{uploadId}/complete` with `{ "sha256": "…", "autoParse": false }` reads the parts in order into one document, as an upload would; it is refused with `upload.hash_mismatch` when the content does not have the hash given, and with `upload.part_invalid` when a number is missing. `DELETE …/uploads/{uploadId}` gives the upload up.

A session neither completed nor given up is removed with its parts by the scheduler once it expires.

A document is read with `GET /rag/v1/datasets/{id}/documents/{docId}` and listed with `GET …/documents` (`status`, `search`, `sort` by `name`, `createdAt` or `sizeBytes`, paging); its original is downloaded from `…/content`, as an attachment, whole or one range of bytes.

### The document lifecycle

![The document lifecycle](images/document-lifecycle.svg)

- **Running** shows the current stage, a percentage, counts (pages, chunks, tokens) and readable messages, pushed to the event stream within 2 seconds of a change.
- **Cancel** a queued or running document; it takes effect within **10 seconds** and the previous indexed version, if any, stays searchable.
- **Retry**: a failed stage is retried automatically with backoff (3 attempts by default). A manual retry resumes from the last completed stage rather than starting again. A permanent failure (corrupt file, unsupported content, a parser that crashed twice) fails the run with a message naming the stage, without retries.
- **Re-parse** replaces a document's chunks **atomically**: the new version becomes searchable in one step and the old one is removed afterwards. Search never sees a partial or empty document.
- Re-running a document whose content and configuration did not change reuses the cached parse results and embeddings, so it makes no embedding calls.
- Every transition is recorded; an illegal one is impossible.

### Other document actions

| Action | Behaviour |
|---|---|
| Enable / disable | A disabled document stays indexed but is excluded from retrieval |
| Rename, delete | Delete removes its chunks and artifacts and its reference to the stored file, and cancels an active run: `PATCH`, `DELETE /rag/v1/datasets/{id}/documents/{docId}`, and `POST …/documents:batch` with `enable`, `disable` or `delete` for up to 500 documents |
| Download | Returns the identical original bytes |
| View and edit metadata | See [Metadata](#metadata) |
| Bulk actions | Parse, cancel, enable, disable, delete over a selection |
| Per-document overrides | Parsing settings and page ranges that apply to that document only, from its next parse on: `PATCH …/documents/{docId}` with `overrides` (`pageRanges`, `ocr`, `vision`, `speechModel`, `parserId`); each one given replaces the dataset's, and `"overrides": {}` clears them |
| Thumbnail | The first page or slide, available before parsing finishes |

### Watching ingestion

- **Dataset ingestion log**: one entry per run with status, duration, stage timings, counts and error, with drill-down to each stage's messages, filtered by status and date. Kept **30 days** by default. A failed run shows the failing stage and its error.
- **Tenant task list**: `GET /rag/v1/ingestion-runs`, all queued and running work of the tenant.
- **Live stream**: `GET /rag/v1/datasets/{id}/events` (server-sent events) pushes progress to callers; it resumes with `Last-Event-ID`.

### Limits and fairness

| Control | Default |
|---|---|
| Maximum pages per run | No cap |
| Embedded images per run | 1,024 |
| Bytes per image | 32 MiB |
| Image bytes per run | 1 GiB |
| Parallel ingestion jobs per worker | 1 (`Prism:Rag:Jobs:Queues:ingestion:Concurrency`) |
| Parallel pages per process (layout analysis) | 2 |

Exceeding an image or size budget skips the excess with a warning instead of failing the run. Workers serve tenants round-robin, so one busy tenant cannot starve the others.

## File store

`/rag/v1/files` and `/rag/v1/folders`.

A tenant-level store of folders and files. Whoever may read the tenant's knowledge reads, downloads and previews files; a caller with `rag.knowledge.create` uploads, imports, renames, moves, deletes and links them, and a link also needs the right to edit the dataset it adds a document to.

- Create folders; upload files or whole folders (the tree is kept); rename, move, download, delete.
- Batch move and batch delete, breadcrumbs, search by name.
- **Link to datasets**: link one or more files to one or more datasets; each link creates a document in the target dataset, and all share one stored copy.
- A **preview** (`…/preview`) of PDF, images, text, Markdown, HTML (sanitised), Office documents (converted), audio and video. HTML, Office, e-book and mail files are converted once, through the parsers, to a page of their text in which nothing runs; the page is kept, so a second preview is immediate.
- **Import a URL**: `POST /rag/v1/files:import` with `url`, and optionally `folderId` and `datasetIds`, fetches the page or file and keeps it as a file, linked to the datasets named. The fetch reaches only public addresses: a private, loopback, link-local or cloud-metadata address is refused, also after a redirect; the response must be within the upload limits of size and type. An operator allows a private host with `Prism:Rag:Knowledge:UrlImport:AllowedHosts`.
- Folder names and file names are unique in their folder whatever their case; an upload of a name that is taken gets a number, such as `report (2).pdf`.
- Deleting a file unlinks and deletes its documents; the stored bytes are removed only when nothing references them any more.
- An optional **malware-scanning hook** quarantines and reports a flagged upload before it becomes available (`Prism:Rag:Security:ContentScanning`).

## Metadata

Documents carry **metadata**: named fields such as `author` or `year` that you can filter searches by (see [Retrieval and search](retrieval-and-search.md#metadata-filters)).

- **Metadata management**: view the union of fields across a dataset's documents with value counts; add, rename and delete fields; edit values per document or in bulk. A bulk change updates the selected documents and their chunk filters.
  - `GET /rag/v1/datasets/{id}/metadata`: every field, configured or held by a document, with its type, the documents that have it and its 50 most frequent values.
  - `PATCH /rag/v1/datasets/{id}/metadata` with `documentIds` (up to 500), `set` (values by field) and `remove` (fields): the documents and the chunks of their active generations change at once; a chunk's own value of a field, such as a table row's, is kept for the fields not named.
  - `POST /rag/v1/datasets/{id}/metadata/fields` adds a field the enrichment generates; `PATCH …/fields/{name}` renames it (every value moves) or changes its type, description and allowed values; `DELETE …/fields/{name}` removes it and every value. The built-in fields keep their names.
  - A document's metadata is what its parse generated (the values every chunk carries alike) merged over what it had: a re-parse replaces the generated fields' values and keeps the others.
- **Auto-metadata**: configure fields a model fills from each document (name, description, type, allowed values), plus the built-in fields `file_name` and `update_time`. See [Enrichment](enrichment-and-knowledge-compilation.md#turning-enrichment-on).
- Documents synchronised from a data source carry source metadata (URL, path, author, modified time) and link back to the source in citations.

## Tag sets


A dataset can be designated as a **tag set**: `PUT /rag/v1/datasets/{id}/tag-source` with `{"enabled": true}` (its `isTagSource` then says so). Its tagged chunks are the examples other datasets are tagged from: a dataset names it in its enrichment settings, `autoTags: {"tagSource": "<dataset id>", "count": 3}` (1 to 10 tags a chunk; see [auto-tags](enrichment-and-knowledge-compilation.md#auto-tags)). The tags are managed on the tag set, across it and every dataset that names it:

- `GET /rag/v1/datasets/{id}/tags` lists them with the number of chunks that carry each, the most used first (at most 500).
- `POST /rag/v1/datasets/{id}/tags:rename` with `{"from": "billing", "to": "payments"}` renames a tag in every chunk that carries it.
- `POST /rag/v1/datasets/{id}/tags:merge` with `{"tags": ["shipping", "delivery"], "into": "logistics"}` makes several tags one; a chunk's weight of the new tag is the sum of theirs.
- `DELETE /rag/v1/datasets/{id}/tags/{tag}` removes a tag from every chunk.

Each change answers with the number of chunks it changed. It applies to the index at once and to the tags a person gave a chunk by hand, so a document parsed again keeps it. Listing needs read access to the tag set; changing it needs edit access.

## Reference

### The API

| Route | Purpose |
|---|---|
| `GET`, `POST /rag/v1/datasets`; `GET`, `PATCH` (with `If-Match`), `DELETE /rag/v1/datasets/{id}`; `GET /rag/v1/datasets/{id}/stats` | Datasets; errors `dataset.not_found` (404), `dataset.name_taken` and `dataset.invalid` (400, by field), `dataset.template_unknown` (400), `dataset.embedding_model_locked` (409), and `model.not_configured` (422) when the tenant has no default embedding model |
| `GET`, `POST /rag/v1/datasets/{id}/documents` (multipart); `/rag/v1/datasets/{id}/uploads` (resumable) | List and upload |
| `GET`, `PATCH`, `DELETE /rag/v1/datasets/{id}/documents/{docId}`; `…/content`; `…/thumbnail` | One document; download (with range support) |
| `POST /rag/v1/datasets/{id}/documents:batch` | Bulk enable, disable, delete |
| `POST /rag/v1/datasets/{id}/documents:parse`, `:cancel`, `:retry` | Ingestion control |
| `GET /rag/v1/datasets/{id}/ingestion-runs`, `GET /rag/v1/ingestion-runs/{id}`, `GET /rag/v1/ingestion-runs` | Ingestion log, run detail, tenant task list |
| `GET /rag/v1/datasets/{id}/events` | Progress stream (SSE) |
| `GET /rag/v1/datasets/{id}/documents/{docId}/chunks` | Chunks in reading order |
| `GET /rag/v1/datasets/{id}/documents/{docId}/chunks` with `available`; `POST …/chunks`; `PATCH`, `DELETE …/chunks/{chunkId}`; `POST …/chunks:batch`; `GET …/edits`; `GET …/parsed` | Chunk editing, the count of manual edits, and the parsed view |
| `GET`, `PATCH /rag/v1/datasets/{id}/metadata`; `POST`, `PATCH`, `DELETE /rag/v1/datasets/{id}/metadata/fields[/{name}]`; `POST /rag/v1/datasets/{id}/embedding-model:check` | Metadata; embedding compatibility check |
| `GET`, `POST /rag/v1/files` (list, search, upload); `GET`, `PATCH`, `DELETE /rag/v1/files/{id}`; `…/content`; `…/preview`; `POST /rag/v1/files:import`, `:move`, `:delete`, `:link`; `POST /rag/v1/folders`; `PATCH`, `DELETE /rag/v1/folders/{id}` | File store |
| `GET /rag/v1/datasets/{id}/edits` | The manual chunk changes of the dataset's documents, which applying its settings drops |
| `PUT /rag/v1/datasets/{id}/tag-source`; `GET /rag/v1/datasets/{id}/tags`; `POST /rag/v1/datasets/{id}/tags:rename`, `tags:merge`; `DELETE /rag/v1/datasets/{id}/tags/{tag}` | Tag sets |
| `GET`, `PUT /rag/v1/datasets/{id}/templates`; `POST /rag/v1/datasets/{id}/documents:reapply` | Template pins; ingesting again what they changed |

### The command-line tool

`prism-rag dataset list|create|get|update|delete|stats|reembed|templates`, `prism-rag document list|upload|parse|cancel|status|delete|download` (`document upload --wait` follows progress to completion), `prism-rag chunk list|get|update|delete`.

### Retention and deletion

- Upload sessions keep their temporary parts for 24 hours.
- Stored bytes are reference-counted; at zero they are deleted after a grace period.
- Ingestion log retention: 30 days by default, with a per-tenant override ([Administration](administration.md#retention)).

## Related

- [Templates and skills](templates-and-skills.md) · [Parsing and chunking](parsing-and-chunking.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Retrieval and search](retrieval-and-search.md) · [Data sources](data-sources.md) · [Ingestion pipeline](../architecture/ingestion-pipeline.md) · [Domain and data](../architecture/domain-and-data.md)
- Design: [sources, ingestion and document intelligence](../../../design/design/05-sources-ingestion-and-document-intelligence.md); low-level design [L05, ingestion](../../../design/low-level-design/L05-ingestion.md)
