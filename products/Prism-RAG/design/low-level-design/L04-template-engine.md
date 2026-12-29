# L04 — Template Engine

The Templates module's core: the template document for each kind, how it is made canonical and identified, how inheritance and references are resolved, the validation rules with their codes, and the life cycle. All of it is new. The engine does no model call and no I/O beyond the stores it is given.

## 1. The document

Every template has the same head.

| Property | Type | Rule |
|---|---|---|
| `template` | String | `prism.rag/1.0`. Another major version is refused; a later minor one is read, with unknown properties kept |
| `kind` | String | `ingestion`, `extraction`, `compilation`, `retrieval`, `ontology`, `profile` (the last two added on 2026-12-26, ADR-R14) |
| `name` | String | As the row's. Optional in a request that names it in the path |
| `description` | String | At most 2,000 characters |
| `extends` | String | A reference to a template of the same kind |
| `labels` | Object of strings | Free. Not part of the identity |

### 1.1 Ingestion

| Property | Type | Rule |
|---|---|---|
| `match.mediaTypes` | List | Media types, with `*` allowed after the slash |
| `match.path` | String | A glob over the document's folder path and name; `**` crosses folders |
| `match.metadata` | A condition group | `all` or `any` of `{ key, operator, value }`, with the operators of the retrieval metadata filter |
| `stages.parse` | Object | `parser` (a plugin id, or `auto`), `isolation`, and the parser's options |
| `stages.chunk` | Object | `chunker` (an id of `chunking.builtin` or a plugin's), the chunker's options, `apply` |
| `stages.enrich` | List | Each `{ enricher, skill?, required?, model?, … the enricher's options }` |
| `stages.extract` | List | References to extraction templates |
| `stages.compile` | String | A reference to a compilation template. It travels with the document, enters the configuration hash and plans a `compile` stage before `index` (L05, section 4.5; C7.1) |
| `stages.embed` | Object | `fields` (of `indexText`, `text`, `questions`, `summary`, `keywords`), `filenameWeight` (0 to 1) |
| `stages.index` | Object | `batchSize`; `rowProjection` for a table template |
| `models` | Object | `chat`, `embedding`, `vision`: model targets |
| `budgets` | Object | `pages`, `images`, `tokens`, `minutes` |

### 1.2 Extraction

| Property | Type | Rule |
|---|---|---|
| `scope` | String | `chunk`, `document`, `dataset`, `message` |
| `skill` | String | A skill reference. Required unless `instructions` is given |
| `instructions` | String | Inline instructions, for a small template that needs no skill. At most 8,000 characters |
| `input` | Object | `select` (`all`, `spread`, `first`, `outline`, `search`), `chunks` (a count), `kinds`, `query` (for `search`), `maxTokens` |
| `output.target` | String | `metadata`, `record`, `graph`, `claims`, `memory`, `artifact:<kind>` |
| `output.schema` | A JSON Schema | Draft 2020-12, restricted to what structured output supports: objects, arrays, strings, numbers, integers, booleans, enumerations, `required`, `description`, `format` |
| `output.kind` | String | For the target `record`: the record kind, stored as `x_<kind>` |
| `output.memoryType` | String | For the target `memory` |
| `map` | Object | A field path to a function reference, or to a list of them applied in order |
| `tools` | List | Function references the model may call |
| `validate` | List | Function references over the whole result |
| `onInvalid` | String | `repair-once`, `drop`, `fail` |
| `model` | String | A model target |
| `limits` | Object | `rounds` (0 to 5), `maxOutputTokens`, `timeoutSeconds` |
| `required` | Boolean | Whether a failure fails the stage |

### 1.3 Compilation

`compilers`: a list of `{ compiler, scope, … options }`, where an option that names an extraction (`extraction`, `claims`) is a template reference. `model`. `quietPeriodSeconds`.

### 1.4 Retrieval

| Property | Type | Rule |
|---|---|---|
| `strategy` | String | A strategy identifier |
| `datasets` | List | Dataset names or identifiers. `fallbackDatasets` likewise |
| `settings` | Object | The pipeline's `RetrievalSettings` |
| `<strategy>` | Object | The strategy's own section, valid against its descriptor's schema: `graph`, `corrective`, `agentic`, `sql` |
| `answer` | Object | `model`, `instructions`, `maxOutputTokens`, `parameters`, `citations` (`markers`, `attribute`, `check`, `inline`), `emptyResponse`, `historyTurns` |
| `postprocess` | List | Function references applied to each passage's text |
| `limits` | Object | `timeoutSeconds`, `maxModelCalls`, `maxTokens` |

### 1.5 Ontology

| Property | Type | Rule |
|---|---|---|
| `entityTypes` | List | Each `{ name, description?, aliases?, examples?, attributes? }`. `name` matches `^[A-Z][A-Za-z0-9_]{0,63}$` and is unique, aliases included |
| `entityTypes[].attributes` | List | Each `{ name, type, description?, normalise? }`; `type` is `string`, `number`, `integer`, `boolean`, `date`; `normalise` a function reference |
| `relationTypes` | List | Each `{ name, description?, from, to, symmetric? }`; `name` matches `^[A-Z][A-Z0-9_]{0,63}$`; `from` and `to` list entity type names |
| `rules.unknownEntityType` | String | `map-or-drop` (default), `keep-as-other`, `fail` |
| `rules.unknownRelationType` | String | `drop` (default), `keep`, `fail` |

An extraction template names it as `ontology`; a compilation template's `graph` and `communities` compilers as their `ontology` option, and may set `entityTypes` to limit them.

Inheritance of an ontology adds to its parent (refinement of section 3, 2026-12-26): `entityTypes` and `relationTypes` are merged by `name`. A child's entry replaces the parent's entry of the same name, and the child's other entries come after the parent's. Every other member follows section 3.

### 1.6 Profile

| Property | Type | Rule |
|---|---|---|
| `architecture` | String | `naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki`, or `custom` |
| `summary` | String | At most 500 characters |
| `requires` | List | Strategy requirement flags the datasets and host must meet |
| `parameters` | A JSON Schema | An object schema. A property may carry `x-prism-ref` (`model`, `ontology`, `skill`, `template:<kind>`, `dataset`) so that a form offers the right picker |
| `ingestion` | List | Ingestion template references, in pin order |
| `ontology`, `compilation`, `retrieval` | String | Template references. A value may be `{{parameter}}` |
| `extraction` | List | Extraction template references |
| `bindings` | Object | A parameter name to a list of `<kind>:<JSON Pointer>` places it is written in the templates applying creates |

Applying a profile (`ProfileApplier`, C5.10): the parameters are checked against the schema and substituted; each template whose values differ from the profile's becomes a tenant template named `<profile>-<kind>-<hash>` (the hash of the template's reference and its values) that `extends` the profile's and holds the values at their pointers, saved and published; publishing the same document again answers `unchanged`, so applying twice publishes nothing new. The templates are made in the order one names another: the ontology and extraction, then the compilation, given the profile's ontology and first extraction in each compiler that names one (written out whole, as a list replaces its parent's), then the retrieval template, then each ingestion template, extended with `stages.compile` naming the compilation. The ingestion references are pinned on the dataset through `ITemplateDatasets.PinAsync`, and `ITemplateDatasets.RecordProfileAsync` records the profile and the retrieval template in the dataset's settings (`profile`, `retrievalTemplate`); both are implemented by the Knowledge module and take the edit right on the dataset. Retrieval and answers give a request that names neither a template nor a strategy the retrieval template its datasets share (`DatasetRetrievalTemplate`). A built-in profile named without a version is its latest version.

The JSON Schema of each kind is embedded in the Templates module and served at `GET /catalog/templates`. The schemas of plugin options are not in it: they are joined at validation from the catalogue.

## 2. Canonical form and identity

```csharp
public static class TemplateCanonical
{
    public static byte[] Bytes(JsonNode resolved);        // UTF-8, RFC 8785: members sorted, shortest numbers, minimal escaping
    public static string Identity(JsonNode resolved);     // SHA-256 of Bytes, lower-case hexadecimal
}
```

| Rule | Detail |
|---|---|
| What is hashed | The resolved document: `extends` merged in, every reference replaced by its pinned form |
| Left out | `name`, `description`, `labels`. Two templates with different names and the same behaviour have the same identity, which is what the caches key on |
| Kept | Every property description inside `output.schema`: the model reads them |
| Lists | In their own order. Order is meaning in `stages.enrich`, `stages.extract`, `compilers`, `map` lists and `tools` |
| Null and absent | Equal: a null member is removed before hashing |
| Defaults | Not written in. A template that states a default explicitly differs from one that does not. `TemplateDefaults.Apply` is run by the consumer of a template, and its version is part of the consumer's stage key instead |

## 3. Inheritance

```
Resolve(document):
    if no `extends`: return document
    parent = Resolve(the published document `extends` names)          // already resolved: published versions are stored resolved
    return Merge(parent, document without `extends`)

Merge(parent, child):
    for each member of child:
        both are objects            -> Merge recursively
        child's value is null       -> remove the member from the result
        otherwise                   -> child's value replaces parent's      (lists replace; they are not concatenated)
    members only in parent are kept
```

| Rule | Detail |
|---|---|
| One parent | No multiple inheritance |
| Same kind | `TPL-202` otherwise |
| Depth | A draft may extend a template that itself was written with `extends`. Since published versions are stored resolved, resolution is always one merge |
| Removing | A child removes a stage or a setting by setting it to null |
| The pin | `extends: builtin/paper@1` is pinned at publication to `builtin/paper@sha256:…`. A new version of the parent does not change a published child |
| Built-in parents across releases | A built-in template's old versions stay in the product, so that a child pinned to one keeps resolving after an upgrade |

## 4. References

| Reference | Written as | Pinned at publication to | Resolved by |
|---|---|---|---|
| A template | `name`, `name@3`, `name@sha256:<hash>`, `builtin/name@1` | `name@sha256:<hash>` | `template_versions`, by tenant, kind and name; `current_version` when no version is given |
| A skill | `name`, `name@<label>`, `name@sha256:<hash>` | `name@sha256:<hash>` | `skill_versions`; `latest_version` when none is given |
| A function | `id@version` | The same | `IFunctionCatalogue`. A version is required: a function's behaviour must not change under a template |
| A plugin | `parsing.pdf`, `title`, `compilation.graph` | The identifier and the plugin's contract version | The plugin registry |
| A model | `route:<name>`, `default:<kind>`, `connection/model` | As written | Prism Gateway, at use. A route is deliberately not pinned |
| A dataset (retrieval) | A name or an identifier | The identifier | The dataset catalogue |

A published version's `refs` column lists what it pinned, so that "what uses this skill version" and "which templates break if this plugin is removed" are queries.

## 5. Validation

```csharp
public sealed record TemplateFinding(string Code, FindingSeverity Severity, string Pointer, string Message) { public string? Fix { get; init; } }

public sealed record ValidationReport(IReadOnlyList<TemplateFinding> Findings, JsonNode? Resolved, string? Identity);
public enum ValidationStage { Draft, Publish }
```

A draft is validated and stored whatever is found. Publication refuses on any error.

Pass 1 — Form

| Code | Checks |
|---|---|
| TPL-101 | The document matches the JSON Schema of its kind |
| TPL-102 | The format version is one this engine reads |
| TPL-103 | The document is at most 256 KB, and nests at most 12 deep |
| TPL-104 | `name` matches the pattern, and does not start with `builtin/` for a tenant's template |

Pass 2 — Inheritance

| Code | Checks |
|---|---|
| TPL-201 | `extends` names a published version the tenant may read |
| TPL-202 | It is of the same kind |
| TPL-203 | A draft does not extend itself |

Pass 3 — Plugins

| Code | Checks |
|---|---|
| TPL-301 | Each plugin named is loaded in this deployment |
| TPL-302 | A stage's options match the schema its plugin's descriptor declares |
| TPL-303 | A parser supports the isolation mode asked for; a chunker's `apply` and a compiler's scope are ones it supports |
| TPL-304 | A strategy named is registered; its section matches its schema |

Pass 4 — References

| Code | Checks |
|---|---|
| TPL-401 | Each template reference resolves, is of the kind its place needs, and is published |
| TPL-402 | Each skill reference resolves |
| TPL-403 | Each function reference resolves, with a version |
| TPL-404 | No cycle: an extraction a compilation names does not name that compilation |
| TPL-405 | A skill with scripts that the template uses as steps needs `ISkillScriptRunner` (an error where the host supplies none) |
| TPL-406 | A function's input schema accepts the type of the field it maps; one used under `tools` has a schema a model can call |

Pass 5 — Models

| Code | Checks |
|---|---|
| TPL-501 | Each model target parses |
| TPL-502 | Each resolves in the tenant's settings of Prism Gateway (a warning in a draft: a route may be added later) |
| TPL-503 | The model's capabilities fit the use: structured output for an extraction, image input for a vision parser, the dimension of an embedding model equal to the dataset's (checked when pinned) |

Pass 6 — Kind

| Code | Kind | Checks |
|---|---|---|
| TPL-601 | Ingestion | After resolution, `parse`, `chunk`, `embed` and `index` are present |
| TPL-602 | Ingestion | `match` is well formed; a metadata condition's operator fits its value |
| TPL-603 | Ingestion | An extraction it names with the scope `message` or `dataset` is refused: an ingestion run extracts from chunks and documents |
| TPL-611 | Extraction | `output.schema` uses only what structured output supports |
| TPL-612 | Extraction | `map` and `validate` name fields that the schema has |
| TPL-613 | Extraction | The target fits the scope and the schema: `graph` has `entities` and `relations` of the required shape; `claims` has a statement and a quote; `metadata` has a flat object of typed fields |
| TPL-614 | Extraction | It has a skill or instructions, and not both |
| TPL-621 | Compilation | Each compiler's scope is one it supports; a dataset-scope compiler that needs another (communities need the graph) has it in the same template |
| TPL-631 | Retrieval | Its datasets exist, the tenant may read them, and they share one embedding model |
| TPL-632 | Retrieval | The strategy's requirements are met by those datasets: a compiled graph, communities, a row projection |
| TPL-641 | Ontology | Type names are unique, aliases included; every `from` and `to` names a declared entity type |
| TPL-642 | Ontology | An attribute's `normalise` function accepts the attribute's type |
| TPL-643 | Extraction | An extraction that names an ontology has the target `graph` |
| TPL-651 | Profile | `parameters` is an object schema; every default is valid against it |
| TPL-652 | Profile | Every `{{parameter}}` and every `bindings` key names a declared parameter; every bound pointer exists in the template it names |
| TPL-653 | Profile | The references name templates of the kind their place needs |
| TPL-633 | Retrieval | The strategy is available in this host (`agentic` needs `IAgenticRetriever`; `corrective` with `web` needs a web search provider) |

Pass 7 — Bounds

| Code | Checks |
|---|---|
| TPL-701 | Budgets and limits are within the deployment's |
| TPL-702 | An extraction's `limits.rounds` is at most 5, and its `tools` at most 16 |

A finding's `Pointer` is a JSON Pointer into the document as the author wrote it. Where a finding arises in the merged form, the engine maps the pointer back through the merge to the child's member, or to `/extends` when the fault is inherited.

## 6. Life cycle

![The life cycle of a template](images/template-life-cycle.svg)

| Operation | Does |
|---|---|
| Save a draft | `UPDATE templates SET draft, draft_hash … WHERE id = $1 AND draft_hash IS NOT DISTINCT FROM $base`. No row: `template.draft_changed` with the current draft. Validates at the draft stage and returns the findings |
| Publish | Validates at the publish stage. Resolves. Computes the identity. If the latest version has that identity, returns it unchanged. Otherwise, in one transaction with the template's row locked: inserts the version with `number = latest + 1`; sets `latest_version` and `current_version`; outbox event `templates.published`; audit record |
| Set current | `current_version` may be set to any published version: this is how a reference without a version is rolled back |
| Roll out an ontology | `OntologyRollout`: round by round, every tenant template whose latest version's `refs` pin an older version of the ontology, or of a template already published again, is published again from its source with those references moved (where its resolved document pins one, the source's value is replaced; a value it inherits from a parent left as it is is written into the source, while one inherited from a parent published again is reached through the new `extends`); the author's draft is put back. The datasets whose pins name an ingestion template published again are pinned to its new version through `ITemplateDatasets.PinAsync`, and `ITemplateDatasets.RequestReapplyAsync` raises `knowledge.dataset_reapply_requested`, on which ingestion reapplies. Built-in templates are not changed |
| Retire | Sets the state. A retired version resolves for what already pins it, and is refused for a new pin or reference (`template.retired`) |
| Delete | A template with no published version that anything pins. Pins are found in `dataset_templates`, `documents.template_version_id`, `memories`, `compile_backlog`, and other versions' `refs` |

**Using a template.** `ITemplateService.ResolveAsync(kind, reference)` returns the stored resolved document. A consumer then applies defaults and binds it to its options type. Resolved templates are cached in process by version identifier, without expiry: a version does not change.

**Pinning on a dataset.** `PUT /datasets/{id}/templates` with an ordered list of references. The engine pins each to a version, checks that all are ingestion templates, that the last has no `match`, and that each one's embedding dimension equals the dataset's; then replaces the rows of `dataset_templates` in one transaction. The answer says how many documents' effective configuration would change. A dataset is created with its pins: `templates` of `POST /datasets`, `builtin/general` when none are given (C7.1; L10, section 2.1). What a dataset keeps besides its pins is its `DatasetSettings`, which every template's documents take (L05, section 1).

## 7. Built-in templates and skills

| Topic | Design |
|---|---|
| Where they are | Embedded resources of the Templates module: YAML files under `Builtin/templates/<kind>/` and skill folders under `Builtin/skills/` |
| Loading | Resolved from the embedded files by the Templates module, not stored: a built-in version's id is made from its identity (`TemplateService.BuiltInId`), so it is the same in every deployment and a pin of it needs no row. A changed built-in is a new file (`name.v2.yaml`), so old versions keep resolving. The design had the migrator upsert them as rows of the tenant `$builtin`; that was not built (L02, section 1.1) |
| Their numbers | A built-in template's version number is part of the product: `builtin/paper@1` means the same in every deployment. A changed built-in is a new number |
| Checked in the build | `BuiltInTemplateTests`: each validates with no finding; each ingestion one passes its parity fixture; the set of identities equals a committed list, so that an accidental change is seen |

## 8. Testing a template

`POST /templates:test`:

```json
{ "template": { "reference": "supplier-contracts" },      // or { "document": { … } } for an unsaved one
  "sample": { "blob": "sha256:9c…" },                      // or { "document": "<document id>" }, or { "text": "…" }
  "stopAfter": "extract", "include": ["blocks", "chunks", "items", "prompts"] }
```

| Kind | What runs |
|---|---|
| Ingestion | The stage runner (L05) with `TestSink` for `index`: under a random document identifier, with stage results under `t/{tenant}/tmp/test/{id}/`, deleted afterwards. `embed` runs only when asked, since it costs |
| Extraction | The extract stage alone, on the sample's chunks |
| Compilation | Its document-scope compilers |
| Retrieval | `IRetrievalService`, with the trace |

The answer lists, for each stage: status, duration, counters, warnings, and the results that `include` names, each cut to a size limit with a link to the full result while the test's blobs exist (15 minutes). `prompts` is returned only to a caller with the editor role on the template, and never includes a secret.

A test is rate-limited for a tenant, tagged as a test in the model usage it causes, and counted against the tenant's model quota like any other use.

As built in C4.9: ingestion and extraction templates are tested on a `text` sample or a file's base64 `content` with its name and media type; `document` and `blob` samples, and compilation and retrieval tests, arrive with C5.1. The ingestion test reads its stage results back and removes its blobs before it answers, so its answer carries the results cut to 50 entries (with `truncated`) and no links. A tenant may run 20 tests a minute on each API host, and a test's model use is recorded under the run `template-test:…`. An unsaved document may carry the `name` it will be published under, which its model use is recorded under.
