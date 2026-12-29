# L07 — Compilation, Graph and Memory

The Compilation and Memory modules at the level of algorithm: compile runs, how the graph is merged and indexed, communities, the access that compiled knowledge carries, and memory's extraction and forgetting. The scheduler and the compilers' own algorithms are the existing code; the graph's records, communities and access are new.

## 1. Compile runs

### 1.1 The backlog

*Stays*, with the template in place of the template group: since C7.1 `compile_backlog` and `compile_runs` record the compilation template version (`template_version_id`) in place of a template group and a chat model, and the model of a run is the template's `model` (L02, section 6).

```sql
-- enqueue: one statement, from the compile stage, from the documents_deleted handler, from a regeneration
INSERT INTO prism_rag.compile_backlog (id, tenant_id, dataset_id, document_id, kind, template_version_id, reason, enqueued_at, available_at)
VALUES (…)
ON CONFLICT (dataset_id, kind, document_id) DO UPDATE
   SET template_version_id = EXCLUDED.template_version_id, reason = EXCLUDED.reason,
       again = (compile_backlog.claimed_by IS NOT NULL),            -- changed while a run holds it: keep it for the next run
       available_at = greatest(compile_backlog.available_at, EXCLUDED.available_at);
```

### 1.2 The scheduler

```
every PollInterval (5 s), in each process with the role 'compilation', while fewer than PerWorker (2) runs are active:
    pick a (dataset, kind) that has items with available_at <= now, none of them claimed,
         whose newest enqueued_at is older than QuietPeriod (60 s),
         and whose tenant has fewer than PerWorkspace (1) runs active
    lease "compile:{dataset}:{kind}" for 5 minutes; if not acquired: next
    claim its items: claimed_by = this, claimed_until = now + 5 min, again = false
    plan = CompilationPlan(added, changed, removed documents; the template version; the resolved model)
    insert compile_runs (status 'running'); run the compiler, renewing the lease and the claim
    success: delete the claimed items where again = false; release the others; compile_runs 'succeeded'; publish compilation.completed
    failure: release the items with available_at = now + Backoff (30 s, doubling with attempts); compile_runs 'failed'
```

A compile run is not resumable in itself. A run that loses its worker gives its items back when the claim expires, and the next run recompiles them, with every per-document contribution found in `compilation_cache`.

### 1.3 What a compiler is given

```csharp
public sealed class CompilationContext                                   // changed
{
    public required TenantId Tenant { get; init; }
    public required DatasetId Dataset { get; init; }
    public DocumentId? Document { get; init; }                           // document scope
    public CompilationPlan? Plan { get; init; }                          // dataset scope: added, changed, removed
    public required JsonElement Settings { get; init; }                  // the compiler's entry in the compilation template
    public required IExtractionService Extraction { get; init; }         // new: runs an extraction template (L06)
    public required IModelResolver Models { get; init; }                 // changed: was a model reference string
    public required Func<CancellationToken, IAsyncEnumerable<CompiledArtifact>> ReadArtifactsAsync { get; init; }
    public required ICompilationCache Cache { get; init; }
}
```

A compiler that asked a model for structure with its own prompt now calls `Extraction.RunAsync(templateReference, input)`. A compiler that writes prose (a tree's summaries, a wiki page, a community report) still calls a chat client itself, with instructions that come from a skill named in its options, and the feature `compilation.<kind>`.

### 1.4 Writing the outcome

`CompilationOutcome` holds artifacts, edges, removed keys and records. The Compilation module writes them in one transaction for `artifacts` and `artifact_edges`, then indexes the records by the generation switch of L03, section 5, with the dataset and kind as the unit. For each artifact it computes `source_documents` (the documents of its source chunks) and its access (section 4) before writing.

## 2. Compilers

| Compiler | Scope | Reads | Writes | Change |
|---|---|---|---|---|
| `compilation.tree` | Document | Chunks and their vectors | Tree nodes as artifacts; `summary` and `tree_node` records; with `claims` set, `claim` records through `builtin/claims` | Claims run on an extraction template |
| `compilation.page_index` | Document | Headings and the outline | A section tree with page ranges | None |
| `compilation.mind_map` | Document | Sections | A hierarchy of topics | The map step runs on an extraction template |
| `compilation.timeline` | Document | Chunks | Events with normalised dates | `builtin/timeline-events`, with `dates.normalise` |
| `compilation.graph` | Dataset | Each document's graph contribution | Entities, relations; `entity` records | Section 3 |
| `compilation.wiki` | Dataset | Each document's concepts and claims | Pages as artifacts; `wiki` records | The records are new |
| `compilation.skills` | Dataset | Document summaries | The navigation directory | None |
| `compilation.communities` | Dataset | The graph | Communities, reports; `community` records | New: section 3.4 |

The algorithms of the first seven are the platform's (its design 05, section 13.2), unchanged except as the last column says.

## 3. The graph

### 3.1 A document's contribution

Produced at ingestion by the extract stage, where the ingestion template lists an extraction with the target `graph`; or by the graph compiler itself for a document that has none, using the extraction its options name.

```json
{ "document": "0196…", "entities":  [ { "name": "Acme GmbH", "type": "organisation", "description": "Supplier of …", "sources": ["c1", "c4"] } ],
                        "relations": [ { "source": "Acme GmbH", "target": "Framework Agreement 2026", "type": "party_to", "description": "…", "strength": 0.9, "sources": ["c4"] } ] }
```

It is cached in `compilation_cache` by the document's chunks hash and the extraction's identity, so that an unchanged document contributes without a model call.

**Under an ontology** (draft 0.2, RAG-ONT): before the contribution is merged, each entity's `type` is classified by `OntologyModel.ClassifyEntity` and each relation by `ClassifyRelation` against its ends' classified types; what is dropped is counted on the compile run (`ontology.mapped`, `ontology.dropped`). An attribute with `normalise` is passed through `IFunctionCatalogue`. The graph and communities compilers take `ontology` (a reference, pinned) and `entityTypes` (a subset of the ontology's names) options; the ontology's identity is in the compilation template's resolved form, and hence in every cache key above.

### 3.2 Merging

```
Merge(dataset, plan):
    for each document in plan.removed + plan.changed: subtract its previous contribution
        for each entity it contributed to: remove the document's description part and its sources; if no source is left: delete the entity and its edges
        for each relation: likewise
    for each document in plan.added + plan.changed: add its contribution
        for each entity e:
            key = entities.resolve(e.name, e.type, dataset)          // normalised name + type; then description similarity >= 0.85 against candidates of that type
            artifact = artifacts[dataset, 'graph', key] or new
            artifact.body.descriptions[document] = e.description     // kept apart, by document, so that one document's part can be removed or hidden
            artifact.sources += e.sources;  source_documents += document
        for each relation r: from = resolve(r.source); to = resolve(r.target)
            edge = artifact_edges[dataset, from, to, r.type] or new;  edge.weight = max(edge.weight, r.strength);  edge.sources += r.sources
    for each entity whose descriptions changed:
        if it has more than 3 descriptions or they exceed 600 tokens: one model call merges them into a summary (feature compilation.graph.describe), cached by their hashes
        else: the summary is their concatenation
```

An entity's artifact keeps each document's description separately beside the merged summary. That is what lets access filter an entity to the documents a caller may read (section 4) and lets a removed document be subtracted exactly.

### 3.3 Entity records

For each entity that was created or changed, one record:

| Field | Value |
|---|---|
| `kind` | `entity` |
| `chunk_id` | The entity's key |
| `title` | Its canonical name |
| `entity_type` | Its type |
| `text` | Its merged summary |
| `keywords` | Its aliases: the names it was resolved from |
| `source_documents` | The documents it rests on |
| `acl_principals`, `acl_documents` | Section 4 |
| `vector` | The embedding of name, type and summary |

Written through `IChunkIndexer` with the compile generation. Deleted entities' records are deleted by key.

### 3.4 Communities

Communities are built at the end of the graph run, when the graph template's `communities` option is given (C5.6). They are artifacts of the `graph` kind under keys `community/<level>/<hash>`, so they need no scheduling of their own and always see the graph the run just wrote. Without the option, a run deletes the communities of an earlier one. The option ships off in the built-in templates until the evaluation of C5.9 says whether global retrieval earns its cost.

```
Compile(dataset, plan):                                     // the end of the graph run, after its entities and relations
    G = the dataset's entities and edges, edge weight = relation weight
    changed = entities touched by the graph run since the last communities run
    if no previous run, or |changed| > 20 % of |entities|:
        levels = Leiden(G, resolution schedule for `levels` levels, seed = hash(dataset id))       // level 0 finest
    else:
        level 0 = the previous level-0 communities that hold no changed entity (and whose members all remain),
                  and Leiden run on the subgraph of the other entities
        levels above = found again from level 0, by aggregation                                      // so ancestors follow
    for each level, for each community c:
        key = 'community/' + level + '/' + hash(level, sorted member keys)
        if artifacts has key, and its report is not the fallback: keep it, unwritten              // members unchanged: report unchanged
        else: Report(c)
    delete community artifacts and records whose key is no longer present
    write edges, on every run: community -> member entity at level 0, community -> child above it (relation 'contains');
                               child -> parent (relation 'part_of')
    // a community's parent is not stored in it: it is the community whose children name it

Report(c):
    if level 0:  input = members' names, types and descriptions, then the relations among them by weight, within maxInputTokens
    else:        input = the reports of c's children
    if reports written at this level in this run >= maxReports: report = Fallback(c)             // no model: title from the highest-degree entity, summary from member summaries
    else: one call with the graph run's chat model, the prompt of skill builtin/community-report, repaired once:
             { title, summary, findings: [ { statement, sources: [numbers of the lines it cites] } ], rating: 0..10 }
             each finding is stored with the keys of the entities its numbers name; a report without a title or a summary,
             even repaired, is the fallback
    artifact body = report; sources = union of members' sources; source_documents = union of members'
```

| Parameter | Default | Meaning |
|---|---|---|
| `levels` | 3 | Levels of the hierarchy |
| `minSize` | 3 | A community smaller than this is merged into its nearest neighbour |
| `findings` | 5 | Findings of one report at most |
| `maxInputTokens` | 6,000 | Input for one report |
| `maxReports` | 200 for a level in one run | The rest get the fallback, and are reported by later runs, most important first by member count |

A community's record: `kind = community`, `level`, `title`, `text` = the summary and findings, `summary`, `source_documents`, access by documents (section 4), and the embedding of title and summary. Like an entity record, a search leaves it out unless it names the kind. A community is shown only to a caller who may read every document it rests on: unlike an entity's, its report cannot be rebuilt without one of them. The navigation service reads them through `CommunitiesAsync` (by level, best rated first) and `CommunityAsync` (by key, with its parent and children), routed as `GET datasets/{id}/graph/communities` and `GET datasets/{id}/graph/community?key=`.

Leiden is implemented in the compilation plugin (`Leiden`), not taken from a library: local moving by modularity gain; a refinement that splits each community into its connected parts; communities smaller than `minSize` merged into the neighbour they are most joined to; aggregation for the next level. Nodes are visited in the order of a hash of the seed and their key, and ties go to the lower community.

Determinism: with a fixed seed and a fixed graph, the Leiden implementation gives the same partition. A test holds that two runs on one graph give equal keys.

## 4. Access to compiled knowledge

Computed by the Compilation module whenever an artifact is written or one of its source documents changes access.

```
Access(artifact):
    docs = artifact.source_documents
    if every document in docs is open:                         access = 'open'
    else:
        P = intersection over the restricted documents in docs of their access_principals
        if kind in (entity, summary of dataset scope, wiki, skills node):     // can be shown in part
            access = 'documents';  acl_documents = the restricted documents
        else if |P| > 0 and |P| <= 64:                         access = 'principals';  access_principals = P
        else:                                                   access = 'documents';  acl_documents = the restricted documents
```

| Kind of record | At retrieval and navigation |
|---|---|
| A document-scope compiled record (`summary`, `tree_node`, `claim`) | Has its one document's `acl_principals`, like a chunk. Nothing new |
| `access = open` | Visible to every reader of the dataset |
| `access = principals` | Filtered on `acl_principals`, like a chunk |
| `access = documents`, for a kind that cannot be shown in part (`community`, a dataset timeline) | Visible only if the caller may read every document in `acl_documents`. Decided after the search, on the candidates: the pipeline's access step computes, once for a request, which restricted documents of the scope the caller may read |
| `access = documents`, for `entity` and `wiki` | Visible if the caller may read at least one source document. What is returned is rebuilt for the caller: the entity's description from the per-document descriptions of readable documents only, its sources and relations limited to readable ones. A wiki page that rests on an unreadable document is withheld as a whole, since its prose cannot be filtered |

The readable set of restricted documents is found by one query on `documents` for the datasets of the scope: those whose `access_principals` overlap the caller's. It is cached for the request.

When a document's access changes: `UPDATE artifacts … WHERE source_documents @> ARRAY[$doc]` recomputes access for each, and their records are patched in place with `ISearchIndex.PatchAsync`.

As built in C5.4: access is decided when compiled knowledge is read, from the source documents and the caller's access to them at that moment (`IDocumentAccessDirectory`), so nothing is stored or patched; a search keeps an entity record only for a caller who may read every source document, and navigation and the artifact routes rebuild a partly readable entity.

## 5. Memory

*Stays*, with two changes: extraction runs on a template, and a user can be forgotten in one call.

### 5.1 Extraction

Job `memory.extract`, queue `memory`:

```
1. index raw messages that have no indexed_at: records of kind 'raw' in memory_d{n}
2. take messages with no extracted_at, oldest first: batches of 40, at most 10 batches a job; group each batch by (end_user, agent_id, session_id)
3. template = the memory's extraction template, or builtin/memory-items@1
   for each group, for each type the memory keeps (semantic, episodic, procedural):
       items = ExtractionRunner.RunAsync(template, scope 'message', messages of the group, options { memoryType })
4. for each item: 
       same = an existing item of the memory with the same normalised text, or cosine >= 0.9 to it, with the same end_user (when the memory is per_user)
       same exists: merge: union source_message_ids; later 'at'; keep the longer validity
       else: insert memory_items; index it
5. mark the messages extracted_at
6. Forget(memory)                                             // 5.2
7. publish memory.items_extracted
```

The model is the extraction template's `model`, feature `memory.extract`, background lane. The template is the memory's (`extraction_template_version_id`, pinned when the memory is saved; C7.1), or `builtin/memory-items`; a tenant template that extends the built-in one carries prompts or a model of its own, in place of the memory's per-type prompts and temperature, which went with C7.1. Only a host without the extraction service asks the memory's `chat_model` directly, with each type's default prompts at temperature 0.

### 5.2 Forgetting by policy

```
while memory.size_bytes > memory.size_limit_bytes:
    oldest = the oldest of: messages that are extracted; items not forgotten            // policy 'fifo', the only one
    a message: delete it and its record
    an item:   set forgotten_at; patch its record (forgotten = true, available = false)
```

Messages not yet extracted are never forgotten: the job extracts first.

### 5.3 Forgetting a user

```csharp
public async Task<Result<UserForgetReport>> ForgetUserAsync(string subject, CancellationToken ct)
```

```
require a principal whose own subject is `subject`, or a tenant administrator: rag.admin.manage (older name knowledge.admin),
    which the authoriser decides as the role matrix's ManageMembers, and for a key its scope `admin`
for each memory of the tenant:
    messages = memory_messages where end_user = subject        -> delete rows; delete records
    items    = memory_items where end_user = subject           -> delete rows; delete records
    items of other owners whose source_message_ids include deleted messages:
        remove those ids; an item left with no source keeps existing only if the memory is 'shared' and its end_user is not the subject
    update memory.size_bytes
audit memory.user_forgotten with counts by memory
return counts by memory
```

It is `UserForgetting` in the Memory module, behind `IMemoryService.ForgetUserAsync` and `DELETE /memories/users/{subject}` (L10, section 5). It runs in the request, whatever the number of rows; running it as an operation resource above 10,000 rows is open, for phase C7. It is idempotent: a second call finds nothing and reports zeros. The indexes on (`tenant_id`, `end_user`) of messages and items (L02, section 7) serve it.

### 5.4 Search

`SearchAsync(MemoryQuery)`: the pipeline's recall and ranking steps over `memory_d{n}` with the memory as the scope, the filter `forgotten = false AND available = true`, the kinds asked for, and `end_user = <the query's>` when the memory's isolation is `per_user`. No reranker by default, five results. The Memory module is the one caller besides Retrieval that may search, and only its own collections.

## 6. Navigation

`INavigationService` is implemented by the Compilation module over `artifacts` and `artifact_edges`.

| Member | Query |
|---|---|
| `RouteAsync(scope, query)` | A pipeline search of `kinds: [summary, tree_node]`, grouped by document, with each document's outline from its page index |
| `StructureAsync(scope, document, query)` | The page index or tree of the document; with a query, the nodes and claims that match |
| `SectionOfAsync(scope, chunkId)` | The page-index node whose chunk list holds the chunk: used by structure expansion |
| `NeighboursAsync(scope, entity, depth, limit)` | `artifact_edges` from and to the entity, by weight, to `depth` (1 or 2), at most `limit`; each with its relation, weight and source chunks; filtered by section 4 |
| `EntitiesAsync(scope, keys)` | The artifacts, rebuilt for the caller |
| `CommunitiesAsync(scope, level, entity)` | Communities of the level, by rating; or those with a `contains` edge to the entity |
| `CommunityAsync(scope, key)` | One, with members and parent |

Every member takes a `NavigationScope` with the principal, and applies section 4. None returns a source chunk the caller may not read.

## 7. Failure and limits

| Condition | Behaviour |
|---|---|
| A model refusal during a compile run | The run fails; items are released with backoff. A refusal the gateway marks as not retryable (a spent quota) sets the backoff to an hour |
| A graph too large for one run | The graph compiler processes changed documents in batches of 200 within one run, committing each batch |
| Communities on a very large graph | Above 200,000 entities the compiler detects at level 0 only on the largest connected components separately, and is recorded as partial in the run's counters |
| A report's model answer is invalid | Repaired once; then the fallback report |
| A memory over its limit with nothing left to forget | Writes are refused with `memory.full` |
