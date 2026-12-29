# L10 — API Contracts

The wire shapes of the routes that are new or changed, the events of an answer and of ingestion, the MCP tools, and the error catalogue. Routes that stay keep the shapes the code has. [Design 09](../design/09-api-hosting-and-operations.md) lists every route; the generated OpenAPI description is the full contract.

## 1. Conventions on the wire

| Topic | Rule | State |
|---|---|---|
| Base | `/rag/v1` (the suite's API conventions, AR-1), the root every route group is mapped under (`EndpointModuleExtensions.ApiRoot`). `/api/v1` is answered as an alias for one major version by the reference API host only: `AddPrismRagLegacyRoot()` rewrites it to `/rag/v1` (L11, section 2); a host that embeds Prism-RAG serves `/rag/v1` alone. The CLI, the import tool and the OAuth callback use `/rag/v1`. Protocol surfaces keep their own paths: `/mcp`, `/health/live`, `/health/ready`, `/openapi/v1.json`, `/scalar`. The tenant is the credential's and is not in any path, save an operator's `/admin/tenants/{tenant}/…` | Changed in C6.6 |
| Actions | A verb that is not a standard method is `POST /{resource}:{verb}` (`:reapply`, `:apply-profile`, `:test`, `:export`, `:erase`) | Stays: the design already used it |
| Security | Every operation declares its security scheme and the permission it needs (`rag.<resource>.<action>`, L09, section 3), and has a summary (AR-2) | New |
| Reference | Scalar at `/scalar` over the description (AR-3), mapped with the description by `MapPrismRagDescription()` (L11, section 2) | New |
| JSON | Camel case; RFC 3339 times in UTC; ISO 8601 durations | Stays |
| Paging | `?cursor=&limit=`; `{ "items": […], "nextCursor": "…" }` | Stays |
| Writes | `Idempotency-Key` on a create; `If-Match` with an entity tag on an update | Stays |
| Long work | `202` with an operation resource | Stays |
| Streams | Server-sent events, a sequence as `id`, resumption by `Last-Event-ID` where the stream has stored events (ingestion). An answer's stream is not resumable: nothing of it is stored | Stays; the last sentence is new |
| Errors | Section 7. Every problem carries `code` and `retryable`. Authentication and tenancy keep Prism-RAG's `access.*` codes; every other code is in one of Prism-RAG's areas: `dataset`, `document`, `source`, `upload`, `template`, `skill`, `retrieval`, `strategy`, `citation`, `memory`, `tenant`, and `profile` and `ontology` with draft 0.2. **Open decision:** the suite's API-surface proposal (AR-5) names shared cross-cutting codes (`auth.unauthenticated`, `auth.forbidden`, `tenant.unresolved`, `tenant.suspended`, …); they are not adopted, and whether Prism-RAG's `access.*` codes are renamed to them is for the owner and the suite to decide. Until then no code is renamed | Changed: `retryable` |
| YAML | A template may be sent and fetched as `application/yaml` | New |
| Tracing | `traceparent` is continued; every answer has `X-Trace-Id` | Stays |

## 2. Templates

`PUT /templates/{kind}/{name}/draft`

```json
{ "baseHash": "5d1c…", "document": { "template": "prism.rag/1.0", "kind": "extraction", "scope": "document", "…": "…" } }
```

`200`

```json
{ "name": "contract-terms", "kind": "extraction", "draftHash": "a7f0…", "updatedAt": "2026-12-24T10:00:12Z",
  "findings": [ { "code": "TPL-502", "severity": "warning", "pointer": "/model", "message": "The route 'extraction' is not defined for this tenant.", "fix": "Define the route in Prism Gateway, or name a model." } ] }
```

`POST /templates/{kind}/{name}:publish` with `{ "draftHash": "a7f0…", "notes": "…" }`

```json
{ "name": "contract-terms", "kind": "extraction", "version": 2, "identity": "sha256:9e41…", "unchanged": false,
  "refs": { "skills": ["contract-review@sha256:3b1e…"], "functions": ["dates.normalise@1", "entities.resolve@1", "json.validate@1"], "models": ["route:extraction"] },
  "publishedAt": "…", "publishedBy": "user:dana@example.org" }
```

| Route | Answers |
|---|---|
| `GET /templates?kind=&search=` | Summaries: name, kind, latest and current version, whether it has a draft, owner |
| `GET /templates/{kind}/{name}` | The template with its draft and its versions' numbers |
| `GET /templates/{kind}/{name}/versions/{n}` | A version: `document` (resolved), `source` (as written), `identity`, `refs`, state. `?form=source` for the author's form |
| `POST /templates:validate` | `{ "document": {…}, "stage": "publish" }` → `{ "findings": […], "identity": "…", "resolved": {…} }` |
| `POST /templates/{kind}/{name}:retire`, `:restore`, `:set-current` | The template |
| `POST /templates/ontology/{name}:roll-out` | `{ "version": 2, "dryRun": true, "reapply": true }` → the templates published again (`kind`, `name`, `fromVersion`, `toVersion`, `problem`) and the datasets pinned again (`datasetId`, `pins`, `affectedDocuments`, `reapplyRequested`, `problem`) |
| `GET /templates/{kind}/{name}/usage` | What pins a version: datasets, documents, memories, other templates |
| `POST /templates:export`, `:import` | An archive of templates and the skills they name; on import, a report of what was created, what existed by identity, and what could not be resolved |

`PUT /datasets/{id}/templates`

```json
{ "templates": [ "supplier-contracts@3", "builtin/general@1" ] }
```

```json
{ "pins": [ { "position": 0, "name": "supplier-contracts", "version": 3, "identity": "sha256:…", "match": { "mediaTypes": ["application/pdf"], "path": "contracts/**" } },
            { "position": 1, "name": "builtin/general", "version": 1, "identity": "sha256:…" } ],
  "affectedDocuments": 412 }
```

`POST /templates:test` — L04, section 8. Its answer:

```json
{ "stages": [
    { "stage": "parse",   "status": "succeeded", "durationMs": 2140, "counters": { "pages": 12, "blocks": 318 }, "warnings": [] },
    { "stage": "chunk",   "status": "succeeded", "durationMs": 35,   "counters": { "chunks": 41 }, "result": { "chunks": [ { "id": "…", "kind": "text", "text": "…", "pages": [1], "headingPath": ["1 Scope"] } ], "truncated": true, "more": "…" } },
    { "stage": "extract", "status": "succeeded", "durationMs": 3900, "counters": { "items": 1, "dropped": 0, "functionCalls": 2 },
      "result": { "items": [ { "template": "contract-terms@2", "target": "metadata", "value": { "effectiveDate": { "from": "2026-03-01", "to": "2026-03-01", "granularity": "day" }, "parties": ["acme-gmbh", "northwind-ltd"] }, "sources": ["c01", "c07"] } ] } } ],
  "usage": { "inputTokens": 6120, "outputTokens": 240 } }
```

### 2.1 Datasets

*As built in C7.1.* A dataset takes ordered ingestion template pins in place of a parsing mode, and keeps only its settings beside them.

`POST /datasets`

```json
{ "name": "contracts", "language": "en", "sharingScope": "private", "embeddingModel": "route:embedding", "priority": 0,
  "templates": [ "supplier-contracts@3", "builtin/general" ],
  "settings": { "metadataFields": [ { "name": "effective_date", "type": "date", "description": "…" } ], "builtInMetadata": ["file_name"],
                "autoTags": { "tagSource": "0195…", "count": 3 } } }
```

| Shape | Fields |
|---|---|
| `CreateDatasetRequest` | `name`; optional `description`, `language` (`en`), `sharingScope` (`private` or `workspace`; stored as `private` or `tenant`, L02, section 1), `embeddingModel`, `priority`, `templates` (references, each `name`, `name@version` or `name@sha256:…`, in order, the last taking every document; `builtin/general` when left out) and `settings` |
| `UpdateDatasetRequest` | Every field optional; `settings` replaces the old settings whole. The pins change only by `PUT /datasets/{id}/templates` (section 2) |
| `DatasetSettings` | `metadataFields` (the metadata a model fills in), `builtInMetadata` (`file_name`, `update_time`), `autoTags` (`tagSource`, `count`); each optional |
| `DatasetDto` | `id`, `name`, `description`, `language`, `sharingScope`, `ownerSubject`, `embeddingModel`, `embeddingDimensions`, `priority`, `templates` (the pins as pinned, `name@sha256:…`, in order), `settings`, `stats`, `createdAt`, `updatedAt`, `isTagSource` |

Gone in C7.1, with the description and both clients re-recorded at the phase's end (188 paths at C6.6, 184 after; commit 0b00bdbe): `GET /catalog/parsing-modes` (the built-in ingestion templates are listed by `GET /templates?kind=ingestion`); `GET`, `POST /compilation-template-groups` and `GET`, `PUT`, `DELETE /compilation-template-groups/{groupId}`; `GET /compilation-templates/builtins`. A compilation template is a template of kind `compilation`, served by the routes above. The schemas `ParsingMode`, `ChunkerSettings`, `IndexerSettings`, `EnrichmentSettings`, `TemplateGroupDto`, `TemplateGroupRequest`, `TemplateDto`, `TemplateRequest`, `TemplateCatalogItem`, `BuiltinTemplateDto`, `MemoryExtractionDto`, `MemoryExtractionRequest`, `MemoryPromptDto` and `MemoryPromptRequest` left the description with them.

## 3. Skills and the catalogue

| Route | Shape |
|---|---|
| `GET /skills?q=&limit=` | `{ "items": [ { "name", "description", "latestVersion", "label"?, "hasScripts", "builtin" } ] }` |
| `PUT /skills/{name}/versions` | `multipart/form-data` with the files and their relative paths, or `application/zip`. Optional `label`. → `{ "name", "version": "sha256:…", "created": true, "files": [ { "path", "role", "sizeBytes", "tokens" } ] }` |
| `GET /skills/{name}/versions/{version}` | Front matter, files, `instructionsTokens` |
| `GET /skills/{name}/versions/{version}/files/{path}` | The file |
| `GET /skills/{name}/versions/{version}/prompt?budget=4000` | The prompt a template would get: `{ "prompt", "included": […], "omitted": […] }`. For an author to see what a model is told |

`GET /catalog/functions`

```json
{ "etag": "W/\"cat-7c2\"", "items": [
  { "id": "dates.normalise", "version": 1, "reference": "dates.normalise@1", "summary": "A date expression to an ISO range.",
    "inputSchema": { "type": "object", "properties": { "value": { "type": "string" }, "reference": { "type": "string", "format": "date" } }, "required": ["value"] },
    "outputSchema": { "type": "object", "properties": { "value": { "type": "object" }, "note": { "type": "string" } } },
    "cost": "constant", "readsReferenceData": false, "provider": "functions.builtin" } ] }
```

`GET /catalog/strategies`

```json
{ "items": [
  { "id": "hybrid", "available": true, "settingsSchema": {} },
  { "id": "corrective", "available": true, "requires": ["graderModel"], "optional": ["webSearch"], "settingsSchema": { "type": "object", "properties": { "rounds": { "type": "integer", "minimum": 0, "maximum": 3, "default": 1 } } } },
  { "id": "agentic", "available": false, "unavailableReason": "No agentic retriever is registered in this host.", "requires": ["hostRetriever"] } ] }
```

`GET /catalog/capabilities` → `{ "agenticRetriever": false, "skillScripts": false, "webSearch": true, "reranker": true, "scanner": false, "search": { "provider": "search.postgres", "lexical": true, "serverSideFusion": true, "regex": true } }`.

`/catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers` each list `{ id, displayName, description, optionsSchema, supports }`.

### 3.1 Ontologies and profiles

*Added on 2026-12-26 (ADR-R14).* Ontologies and profiles are template kinds, served by the template routes of section 2 with `kind` `ontology` or `profile`. Two routes are their own:

| Method and path | Body | Answer |
|---|---|---|
| `GET /catalog/profiles` | — | `[ { name, architecture, description, summary, parameters, requires, available, unavailable? } ]`, the built-in profiles, with an entity tag (C5.10; a tenant's profiles are listed by `GET /templates?kind=profile`) |
| `POST /datasets/{id}:apply-profile` | `{ profile, parameters, dryRun }` | `{ profile, dryRun, templates: [ { kind, reference, created, overrides } ], ingestionPins: [references], affectedDocuments, retrieval, findings }`. `422` with `findings` when the parameters are not valid; `404` for an unknown profile (C5.10) |
| `GET /catalog/ontologies` | — | The ontologies the tenant may read, built-in and its own, with their type names |

## 4. Retrieval and answers

`POST /retrieval`

```json
{ "question": "What is the notice period for termination?", "template": "contracts-kb", "datasets": [], "documents": [],
  "history": [], "settings": { "topN": 6 }, "includeTrace": true }
```

```json
{
  "strategy": "corrective", "completeness": { "state": "complete" },
  "identity": { "kind": "user", "subject": "dana@example.org", "accessListsApplied": true },
  "chunks": [
    { "ref": "r1.eyJ…", "chunkId": "8f3k…", "kind": "text", "text": "Either party may terminate …", "highlighted": "Either party may <em>terminate</em> …",
      "document": { "id": "0196…", "name": "Framework Agreement 2026.pdf" }, "datasetId": "0195…",
      "pages": [14], "positions": [ { "page": 14, "box": [72, 310, 523, 372] } ], "headingPath": ["12 Term and termination"],
      "metadata": { "effectiveDate": "2026-03-01" }, "sourceUrl": null, "via": null,
      "scores": { "relevance": 0.83, "keywordSimilarity": 0.61, "semanticSimilarity": 0.79, "featureBoost": 0.0 },
      "grade": { "grade": "relevant", "score": 0.92 } } ],
  "documents": [ { "id": "0196…", "name": "Framework Agreement 2026.pdf", "datasetId": "0195…", "hits": 3, "bestScore": 0.83 } ],
  "total": 6,
  "trace": { "query": "notice period termination", "steps": [ { "id": "scope", "order": 100, "durationMs": 4, "candidates": 0, "notes": [] } ],
             "strategy": { "rounds": [ { "round": 0, "query": "…", "graded": 24, "confidence": 0.78, "decision": "sufficient" } ] } }
}
```

Without `template`, the request is the platform's, and its response gains only `strategy`, `completeness`, `identity` and `ref`. Existing clients are unaffected.

`POST /answers`

```json
{ "question": "What is the notice period for termination?", "template": "contracts-kb",
  "history": [ { "role": "user", "text": "We are reviewing the Acme agreement." } ],
  "answer": { "citations": "structured" }, "stream": true }
```

Events (`text/event-stream`):

| `event` | `data` |
|---|---|
| `retrieval.completed` | `{ "strategy", "completeness", "identity", "sources": [ { "id": 1, "kind": "corpus", "ref", "chunkId", "documentId", "documentName", "datasetId", "pages", "positions", "score", "sourceUrl" } ] }` |
| `content.delta` | `{ "text" }` |
| `reasoning.delta` | `{ "text" }` |
| `citations` | `{ "citations": [ { "start": 0, "end": 61, "sources": [1] } ] }` |
| `answer.revised` | `{ "text", "citations", "removed": [ { "text", "reason" } ] }`. Only with the answer check |
| `usage` | `{ "inputTokens", "outputTokens", "byFeature": { "answers.generate": {…}, "retrieval.grade": {…} } }` |
| `answer.completed` | `{ "text", "citations", "sources", "unsupported": [], "completeness" }` |
| `error` | A problem object (section 7) |

With `"stream": false` the answer is `answer.completed`'s data, with `usage` beside it. With `"citations": "inline"`, `text` carries `[n]` markers at span ends. As built in C5.2: completeness is `{ "partial", "bound" }`; `usage` has the answer call's tokens without `byFeature`; `answer.revised` and `unsupported` arrive with the answer check (C5.3).

`POST /citations:attribute`

```json
{ "text": "The notice period is ninety days [ID:1].", "sources": [ { "id": 1, "ref": "r1.eyJ…" }, { "id": 2, "ref": "r1.eyK…" } ], "attribute": true }
```

→ `{ "text": "The notice period is ninety days.", "citations": [ { "start": 0, "end": 33, "sources": [1] } ], "sources": [ … ] }`. A source may be `{ "id", "text" }` in place of a ref, for text the caller obtained elsewhere; such a source is marked `kind: "supplied"` and has no document.

## 5. Tools, graph, memory, access

`POST /tools/<name>`: each takes `{ "datasets": […], "documents"?: […], … the tool's parameters }` and answers `{ "items": […] }`, each passage item with a `ref` (C5.7). A dataset the caller may not read is `404`; a tool the store or the compiled knowledge cannot serve is `409 tool.unavailable`; a limit broken is `422`.

| Route | Parameters | Item |
|---|---|---|
| `tools/grep-chunks` | `pattern` (case by the pattern, `(?i)`) | `ref`, `chunkId`, `document`, `documentName`, `dataset`, `pages`, `ordinal`, `snippet` |
| `tools/search-keyword-chunks`, `tools/search-semantic-chunks` | `queries[]` (1 to 5) | as above, with `score` |
| `tools/read-chunks` | `document`, `chunks[]`, `neighbours` | as above, with `text` in place of `snippet`; and `documentChunksTotal` |
| `tools/search-metadata` | `conditions[]`, `logic` | `document`, `name`, `chunks` |
| `tools/navigate-tree` | `query` | `dataset`, `document`, `title`, `outline`, `score` |
| `tools/navigate-structure` | `document`, `query` | `outline`, `claims[]` (`statement`, `quote`, `chunkId`, `ref`) |
| `tools/graph-neighbours` | `entity`, `depth` | `{ "entities": […], "relations": [ { "from", "to", "relation", "weight", "depth", "fromName", "toName", "sourceChunkIds" } ] }`: chunk ids, not refs, as a relation's source chunk is known without its document |

| Route | Shape |
|---|---|
| `GET /datasets/{id}/graph/entities?q=&type=&cursor=` | `{ "items": [ { "key", "name", "type", "description", "sourceDocuments", "degree" } ] }`, each rebuilt for the caller |
| `GET /datasets/{id}/graph/communities?level=&limit=` | `[ { "dataset", "key", "level", "title", "summary", "rating", "findings": [ { "text", "entities" } ], "members", "children", "parent", "sourceDocuments", "fallback" } ]`, best rated first, only those resting on documents the caller may read (C5.6) |
| `GET /datasets/{id}/graph/community?key=` | One community of the shape above; `404` when there is none the caller may see. The key holds slashes, so it is a query parameter |
| `POST /memories`, `PUT /memories/{id}` | `MemoryRequest` gains `extractionTemplate`: the extraction template its items are extracted with, `name`, `name@version` or `name@sha256:…`, pinned when the memory is saved; `builtin/memory-items` when left out. Its per-type `prompts` and `temperature` are gone (C7.1; L07, section 5.1). `MemoryDto.extractionTemplate` is the template as pinned, `name@version` |
| `POST /admin/search/migrate` | `SearchMigrationRequest` `{ "target"?, "schema"? }`: `target`, the provider key of a store to copy into, is optional since C7.2; with `"schema": true` and no target, the collections of the store the hosts use are brought to the schema of the build (L03, section 3). `202` with an operation, kind `search.migrate` or `search.migrate_schema`; the latter's result is `SearchSchemaMigrationResult` `{ "store", "collections": [ { "collection", "mode": "altered" \| "current" \| "rebuilt", "records" } ] }` |
| `DELETE /memories/users/{subject}` | The caller's own subject, or a tenant administrator (L07, section 5.3). → `200` `{ "memories": [ { "id", "name", "messages": 41, "items": 9 } ], "total": { "messages": 41, "items": 9 } }`; a second call reports zeros. It runs in the request |
| `GET /whoami` | `{ "tenant", "kind", "subject", "groups", "permissions", "datasetScope" }` |
| `POST /api-keys` | `{ "name", "permissions": […], "datasetScope"?: […], "expiresAt"? }` → `{ "key": { … }, "secret": "prk_…", "value": "prk_…" }`: the key, and its value (`value` and `secret` are the same), shown this once |
| `GET /api-keys`, `DELETE /api-keys/{id}` | A key: `{ "id", "name", "prefix", "scopes", "resourceScope", "role", "permissions", "createdBy", "expiresAt", "lastUsedAt", "revokedAt", "createdAt" }`. `permissions` and `createdBy` are new; `createdBy` is the subject the key acts as |
| `PUT /grants` | `{ "resource": { "kind": "dataset", "id": "…" }, "principal": "group:legal", "role": "reader" }` → the grant |
| `DELETE /grants?resourceKind=&resourceId=&principal=` | `204`. The principal as `user:<subject>` or `group:<group>` |
| `PUT /admin/tenants/{tenant}` | `{ "displayName"?, "state"?, "ownDomains"?: ["example.org"] }`: `ownDomains` replaces the tenant's own domains, at most 50 host names. → `TenantResponse` `{ "tenant", "displayName", "state", "updatedAt", "ownDomains" }` |
| `PUT /admin/tenants/{tenant}/limits` | `{ "documents": 100000, "storageBytes": 107374182400, "chunks": 5000000, "concurrentIngestion": 4, "datasets": 200, "memories": 50 }`: replaces the tenant's limits; a kind left out loses its row and takes the defaults (L09, section 7) |
| `POST /admin/tenants/{tenant}:erase` | `202` with an `OperationResponse` and `Location: /operations/{id}`; the operation's result is counts by store and module. `409 tenant.erase_own` for the caller's own tenant |
| `POST /admin/tenants/{tenant}:export` | `202`; the archive's manifest is `prismrag.tenant-export`, with the tenant. No import route |
| `GET /admin/deletion-check?kind=tenant&tenant=` | The remnants of each store, and whether the deletion is complete |

A resource that has an owner names it as `ownerSubject`, a string (it was `ownerUserId`, a UUID). A sync run's counters carry `unmapped`, the source principals that granted nobody (L05, section 8).

## 6. Ingestion events and the MCP server

`GET /datasets/{id}/events` is unchanged in form. Its events:

| `event` | `data` |
|---|---|
| `ingestion.progress` | `{ "runId", "documentId", "status", "stage", "progress", "counters", "version" }`. `id` is the run's `version` |
| `ingestion.stage` | `{ "runId", "stage", "status": "running" \| "succeeded" \| "skipped" \| "failed", "durationMs"?, "warnings"? }`. New: `skipped` |
| `compilation.status` | `{ "kind", "state": "idle" \| "pending" \| "running" \| "failed", "pending": 12 }` |

MCP tools mirror the routes. A tool's input schema is the route's request schema, and its result has `structuredContent` with the route's response and a text rendering for a model.

| Tool | Route |
|---|---|
| `list_datasets`, `list_documents` | `GET /datasets`, `GET /datasets/{id}/documents` |
| `retrieve` | `POST /retrieval` |
| `answer` | `POST /answers` with `stream: false` |
| `read_chunks`, `search_metadata`, `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `navigate_tree`, `navigate_structure`, `graph_neighbours` | `POST /tools/…` |
| `search_memory`, `write_memory` | `POST /memories/{id}/items/search`, `POST /memories/{id}/messages` |
| `list_skills`, `read_skill` | `GET /skills`, `GET /skills/{name}/versions/{version}` with its `SKILL.md` |

Every tool is annotated read-only except `write_memory`, which needs the permission to edit the memory and the scope `agents:run`, decided by the memory routes' resolver and the authorizer. The text rendering of passages wraps each in `<source ref="…" document="…" page="…">` and says, once, that sources are reference material. `read_skill` takes a skill's reference (a name, or `builtin/name`, for its latest version; `name@label`; `name@sha256:…`) and gives its instructions within a token budget. A search tool the store cannot serve is left out of the list (C5.7).

## 7. Errors

```json
{ "type": "https://prism.example/errors/retrieval.template_widened", "title": "The request widens its template.", "status": 422,
  "code": "retrieval.template_widened", "detail": "'topN' may be at most 8 under the template 'contracts-kb'.",
  "retryable": false, "traceId": "4bf9…", "errors": [ { "field": "settings.topN", "code": "max", "message": "…" } ] }
```

| Code | Status | When |
|---|---|---|
| `access.unauthenticated`, `access.tenant_missing` | 401 | No credential; a token without a tenant |
| `access.forbidden` | 403 | An action on something the caller can see |
| `access.tenant_unknown`, `access.tenant_suspended` | 403 | — |
| `access.tenant_erasing` | 410 | The tenant is being erased (`ErrorKind.Gone`) |
| `request.invalid` | 400 | A body the request cannot read: a property the request does not have, or a value of the wrong type (C7.4; it was `internal` before) |
| `not_found` | 404 | Also for a resource the caller may not read |
| `tenant.erase_own`, `tenant.erase_incomplete` | 409, — | Erasing the caller's own tenant; an erasure whose check still found remnants after three passes (the operation's failure) |
| `quota.exceeded` | 409 | A knowledge limit: the kind, the limit, the use |
| `rate_limited` | 429 | With `Retry-After` |
| `template.draft_changed`, `template.invalid`, `template.not_found`, `template.retired`, `template.in_use` | 409, 422, 404, 409, 409 | L04 |
| `skill.invalid`, `skill.not_found` | 422, 404 | A folder without `SKILL.md`; a bad path |
| `retrieval.template_widened`, `retrieval.invalid_settings`, `retrieval.mixed_embedding_models` | 422 | L08, section 1 |
| `strategy.unknown`, `strategy.unavailable`, `strategy.requirements_missing` | 422, 409, 409 | The reason is in `detail` |
| `tool.unavailable` | 409 | The store lacks the capability |
| `citation.bad_ref` | 422 | A ref that is expired, forged or not readable |
| `document.run_in_progress`, `upload.quarantined`, `upload.scan_unavailable`, `upload.too_large` | 409, 422, 503, 413 | Stay |
| `dataset.embedding_model_locked`, `dataset.template_dimension_mismatch` | 409, 422 | — |
| `memory.full`, `memory.locked` | 409 | — |
| `source.needs_authorization`, `source.prune_awaiting_confirmation` | 409 | — |
| `dependency.unavailable` | 503 | The search store, the blob store or the queue. Retryable |
| `model.*`, `quota.*` (tokens and cost), `gateway.*` | Prism Gateway's | Passed through, with its `retryable` |
| `internal` | 500 | With a trace identifier and no detail |

Codes are stable. A message is for a person and may change. A client decides by `code` and `retryable`.

`retryable` is on every problem, and the `Problem` schema of the description declares it. It is `true` for the statuses 408, 429, 502, 503 and 504, and `false` otherwise, unless the error that made the problem states its own (`Error.Retryable`, as Prism Gateway's codes do), which the problem keeps. The title of `ErrorKind.Gone` is given, like the other kinds' titles, in the five languages of the problem titles. `ErrorShapeTests` holds that every problem has a code of this catalogue and a `retryable`.

The codes for authentication and tenancy stay `access.*`. The suite's shared codes of its API-surface proposal (AR-5: `auth.*`, `tenant.unresolved`, …) are not adopted; that is an open decision for the owner and the suite (section 1).

## 8. Compatibility

| Rule | Check |
|---|---|
| A minor release adds routes, optional request fields and response fields, and enumeration values where a client is told to tolerate unknown ones (event types, `kind`, `via`, finding codes) | `ApiCompatibilityTests` compares the generated description with the last released one (`openapi/released/*`) and fails on a removal, a rename, a type change, a new required field, or a narrowed enumeration. Seeded cases of each pass today; the comparison with a released description is skipped until the first release (C7.6) records one. `openapi/v1.json` is the recorded description of the build (188 paths at C6.6, 184 at C7.1), from which the .NET client (namespace `Generated.Rag.V1`) and the TypeScript client are generated |
| The MCP tool list may grow. A tool's name and its required parameters do not change | The same test, over the generated tool list |
| The clients follow the description | `ClientContractTests` calls each route group with the .NET client against a test host. The TypeScript client has its own tests over a stub; the Python client is built from the description by the target `python-client` |
| The template format `prism.rag/1.0` accepts new optional properties in a minor release | A fixture of every published built-in template of earlier releases must still validate and keep its identity |
| A deprecated route answers with a `Deprecation` header for at least 12 months | A test lists deprecated routes and their dates |
