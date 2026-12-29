# 04 — Templates, Skills and Functions

How ingestion, extraction, compilation and retrieval are configured. This is the part of Prism-RAG with no predecessor as such: it replaces five scattered mechanisms of the platform with one, and it is what the owner's decision R2 asks for. The Templates module owns it.

## 1. What it replaces

| In the platform | Was | Becomes |
|---|---|---|
| A chunking template (`ParsingMode.Template`) | A name that selects a chunker | The `chunk` stage of an ingestion template |
| A built-in pipeline | One of thirteen embedded canvas documents | A built-in ingestion template |
| A custom pipeline | A canvas a person draws, in `pipelines` and `pipeline_versions` | An ingestion template a person writes, or Prism AI Studio draws |
| `ParserSettings`, `ChunkerSettings`, `IndexerSettings`, `EnrichmentSettings` of a dataset | Settings without a version | Stage settings of the pinned template |
| A compilation template group | Compilers with prompts, in `compilation_template_groups` | A compilation template |
| Retrieval settings of an assistant; a saved query's settings | Settings stored with something that leaves | A retrieval template |
| Stored prompts of enrichers and compilers | Text a dataset may replace | The instructions of a built-in skill, which a template may replace by naming another |
| The memory's `extraction` settings | JSON on the memory | An extraction template |

## 2. The template document

```yaml
template: prism.rag/1.0        # the format's version
kind: ingestion                # ingestion | extraction | compilation | retrieval
name: supplier-contracts       # unique in its tenant and kind
description: Contracts with suppliers, in PDF and Word.
extends: builtin/paper@1       # optional
# … the body of its kind
```

| Property | Rule |
|---|---|
| Form | Stored as canonical JSON. YAML is read by the API (`Content-Type: application/yaml`) and the command line, and converted |
| Name | Lower-case letters, digits and hyphens, at most 64. `builtin/` is reserved for what ships |
| Version | A published version has a number that rises by one, and an identity: the SHA-256 of its canonical, resolved form. A reference is `name@number` or `name@sha256:<hash>`; the first is resolved to the second when the referring template is published |
| `extends` | One template of the same kind. Resolved at publication by merging the child over the parent, object by object; a list replaces the parent's list. The stored published form has no `extends` |
| References | To a model: `route:<name>`, `default:<kind>` or `connection/model`, as Prism Gateway reads them. To a skill: `name@version`. To a function: `id@version`. To a template: as above. To a plugin: its identifier |
| Life cycle | `draft` → `published` → `retired`. Only a draft can be edited. Publishing validates. Retiring hides a version from new pins and keeps it for existing ones |
| Tenancy | A template belongs to a tenant. Built-in ones belong to none and are readable by all |
| Access | By grant, as a dataset: a reader may pin, an editor may change drafts, an owner may publish and retire |

## 3. Ingestion templates

```yaml
kind: ingestion
match:
  mediaTypes: [application/pdf]
  path: "contracts/**"
  metadata: { all: [ { key: source, operator: "=", value: sharepoint } ] }
stages:
  parse:   { parser: parsing.pdf, mode: layout, isolation: parserHost, pages: { max: 2000 } }
  chunk:   { chunker: title, mode: hierarchy, level: 2, chunkSize: 512, overlap: 10, apply: [ text.normalise@1 ] }
  enrich:  [ { enricher: keywords, topN: 6 }, { enricher: summary, required: false } ]
  extract: [ contract-terms@2, parties-and-relations@1 ]
  compile: contract-knowledge@1
  embed:   { fields: [indexText, questions], filenameWeight: 0.1 }
  index:   { }
models:    { chat: route:extraction, embedding: default:embedding }
budgets:   { pages: 2000, images: 500, tokens: 2000000, minutes: 30 }
```

| Topic | Design |
|---|---|
| Stages | `parse`, `chunk`, `enrich`, `extract`, `compile`, `embed`, `index`, always in that order. `parse`, `chunk`, `embed` and `index` are required; a template that inherits has them from its parent |
| A stage's settings | The plugin's identifier and that plugin's own options, validated against the schema the plugin's descriptor declares. `apply` on a stage names functions run on the stage's output |
| `match` | Media types, a path pattern over the document's name and folder, and metadata conditions with the operators of retrieval's metadata filter. A template without `match` accepts everything |
| What a dataset pins | An ordered list in `dataset_templates`. Selection is the first match. The last entry must have no `match`, so that every document is treated |
| A document's own choice | A document may pin one template and override stage settings. The effective configuration is the resolved template with the overrides, and its hash is the run's `config_hash` |
| `models` | The targets the stages use where a stage names none. A missing entry falls back to `Prism:Rag:Models`, and then to the tenant's default in Prism Gateway |
| `budgets` | Limits for one run. They can only lower the deployment's |
| Built-in templates | `builtin/general`, `one`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`, and `enriched`. Each is the platform's embedded pipeline of that name, written as a template |
| Changing a pin | New documents use the new version. Existing ones keep their generation until `POST /datasets/{id}/documents:reapply`, which answers first with how many documents would be re-ingested |

## 4. Extraction templates

```yaml
kind: extraction
scope: document                 # chunk | document | dataset | message
skill: contract-review@sha256:3b1e…
input:  { select: spread, chunks: 8, kinds: [text, table] }
output:
  target: metadata              # metadata | record | graph | claims | memory | artifact:<kind>
  schema:
    type: object
    properties:
      effectiveDate: { type: string, format: date, description: The date the contract takes effect. }
      termMonths:    { type: integer, minimum: 0 }
      parties:       { type: array, items: { type: string } }
    required: [effectiveDate, parties]
map:      { effectiveDate: dates.normalise@1, parties: entities.resolve@1 }
tools:    [ dates.normalise@1, lookup.reference@1 ]
validate: [ json.validate@1 ]
onInvalid: repair-once          # repair-once | drop | fail
model:    route:extraction
limits:   { rounds: 3, maxOutputTokens: 2000 }
```

| Topic | Design |
|---|---|
| `scope` | What one call reads: each chunk; one document through selected chunks; a dataset through its compiled summaries; a batch of conversation messages |
| `input.select` | `all` (within the model's window), `spread` (evenly through the document), `first`, `outline` (headings and opening chunks), or `search` with a query, which uses the retrieval pipeline over the document |
| `output.schema` | A JSON Schema. Its property descriptions are what the model reads, so they are part of the template's meaning and of its hash |
| Targets | `metadata`: typed fields on every chunk of the document, and on the document. `record`: one searchable record for each item, of a `kind` the template names. `graph`: `entities[]` and `relations[]`, into the artifact tables through the existing resolution. `claims`: statements with a verbatim quote and the chunk they came from. `memory`: items of a declared type. `artifact:<kind>`: handed to the compiler of that kind as its contribution |
| The call | Structured output through Prism Gateway, on the background lane, with the feature `ingestion.extract.<template>`. The prompt is assembled in a fixed order: the skill's instructions; the schema; the tools; then the selected content in delimited source blocks |
| `tools` | Functions the model may call. They are served in process, by function invocation of `Microsoft.Extensions.AI`, for at most `limits.rounds` rounds. A function is deterministic and pure ([document 03](03-ports-and-plugins.md), section 2.1), so nothing a model calls here can change anything |
| `map` | A function for a field, applied to each value after the call. A value a function cannot map is left out, with a warning |
| `validate` | Functions over the whole result, then the schema itself |
| `onInvalid` | `repair-once`: the invalid answer and the error are sent back once. `drop`: the item is left out, with a warning. `fail`: the stage fails |
| Sources | Every item records the chunk identifiers that were in the call that produced it. A claim records the one chunk its quote was found in, and is dropped if the quote is not in it |
| Cache | Keyed by the hash of the selected content, the template's identity and the model. A hit costs nothing |
| What it is not | An agent. No external tool, no MCP server, no sandbox, no approval, no loop beyond the bound. A task that needs one of those is an agent's, in Prism-Agents |

## 5. Compilation and retrieval templates

```yaml
kind: compilation
compilers:
  - { compiler: compilation.tree, scope: document, threshold: 0.6, maxDepth: 3, claims: claims-default@1 }
  - { compiler: compilation.graph, scope: dataset, extraction: parties-and-relations@1 }
  - { compiler: compilation.communities, scope: dataset, levels: 3, report: { maxTokens: 400 } }
model: route:compilation
```

```yaml
kind: retrieval
name: support-kb
strategy: corrective            # hybrid | graph | corrective | agentic | sql
datasets: [ product-manuals, release-notes ]
settings:                       # the pipeline's settings, design 07
  topN: 8
  rerankModel: default:rerank
  multiTurn: true
  metadataFilter: { mode: auto }
corrective: { rounds: 1, sufficient: 0.7, insufficient: 0.3, refine: true, web: false }
answer:
  model: route:answers
  instructions: Answer from the sources. Say so when they do not hold the answer.
  citations: { markers: true, attribute: true, check: false }
  emptyResponse: I could not find that in the documentation.
```

| Kind | Rule |
|---|---|
| Compilation | Names compilers, each with its scope and options. A compiler that extracts names its extraction template. An ingestion template's `compile` stage names a compilation template: its document-scope compilers run in the run, and its dataset-scope ones are queued |
| Retrieval | Names a strategy, the datasets it may read, the pipeline's settings, the strategy's own section, and how an answer is generated. A request that names the template may narrow it: fewer datasets, a lower `topN`, an added filter. It cannot add a dataset, raise a bound or change the strategy |

## 6. Validation

A template is validated when a draft is saved (findings are returned and the draft is stored anyway), and when it is published (an error refuses the publication).

| Pass | Checks |
|---|---|
| 1 | The document against the JSON Schema of its kind and format version |
| 2 | `extends` resolves, is of the same kind, and forms no cycle |
| 3 | Each plugin named exists; each stage's options match the schema its descriptor declares |
| 4 | Each skill, function and template reference resolves to a published version the tenant may use. A skill with scripts requires a script runner in the host |
| 5 | Each model target parses, and resolves in the tenant's Prism Gateway settings |
| 6 | Kind-specific: an ingestion template has its required stages; an extraction's `map` names fields that exist and functions whose input type fits; a `graph` target's schema has entities and relations; a retrieval template's datasets exist, share one embedding model, and its strategy is available in this host |
| 7 | Budgets and limits are within the deployment's |

A finding has a code (`TPL-nnn`), a severity, a JSON Pointer into the template, a message and a fix. [L04](../low-level-design/L04-template-engine.md) lists them.

## 7. Trying a template

`POST /templates:test` takes a template (a draft, a published version, or a document in the request) and a sample.

| Kind | The test | Returns |
|---|---|---|
| Ingestion | Runs the stages on the sample file, under a document identifier that no dataset has. The index stage writes nothing | For each stage: its duration, counters, warnings and result: the parsed blocks, the chunks, the enriched fields, the extracted items |
| Extraction | Runs on the sample's chunks, or on chunks of a named document | The prompt as assembled (for the template's owner), the raw answer, the mapped and validated result, each function call |
| Retrieval | Runs a question | Passages, and the trace |
| Compilation | Runs its document-scope compilers on the sample | The artifacts |

A test uses the real models through Prism Gateway, tagged as a test, and the caches. Its stage results are deleted when it ends.

## 8. Skills

| Topic | Design |
|---|---|
| Form | The Agent Skills form: a folder with `SKILL.md` (front matter with `name` and `description`, optional `license` and `compatibility`; a body of instructions), any files beside it, and optionally a `scripts` folder |
| Storage | Files in the blob store under `skill/{skill}/{version}/`. Rows in `skills`, `skill_versions`, `skill_files` |
| Version | The SHA-256 over the sorted list of each file's path and content hash. Uploading the same folder twice gives the same version. A label can be given to a version |
| Upload | `PUT /skills/{name}/versions` with an archive, or file by file. The archive is checked as any upload is: size, count, nesting, and the scanner |
| Use in a template | The template names `name@version`. At a call, the instructions are placed first in the prompt, then the files the instructions refer to by relative path, in the order they are referred to, within the template's token budget for the skill (4,000 tokens by default). A file that does not fit is named and left out, with a warning |
| Use by a caller | `GET /skills` lists and searches (name and description are indexed); `GET /skills/{name}/versions/{version}` describes; `GET …/files/{path}` reads. An agent's skills provider can be built over these |
| Scripts | A template step may name a script of its skill as a function-like step (`apply: [ script:normalise.py ]`). It runs through `ISkillScriptRunner`, which a host supplies. Prism-RAG ships none: validation pass 4 refuses such a template where there is no runner |
| Trust | A skill is its tenant's configuration, written by someone with the editor role. It is never taken from an ingested document, and an ingested document cannot change what a skill says |
| Built-in | `builtin/metadata-fields`, `builtin/entities-and-relations`, `builtin/claims`, `builtin/timeline-events`, `builtin/memory-items`, `builtin/keywords`, `builtin/questions`, `builtin/summary`. Their instructions are the platform's stored prompts |
| Not to be confused with | The compiled artifact of kind `skills`, a navigable directory of a dataset's documents (FR-KC-016). These documents call it the navigation directory; its kind keeps its name in the data |

## 9. Functions

| Topic | Design |
|---|---|
| Contract | `IKnowledgeFunction`: a descriptor, and `InvokeAsync(input, context)` from a JSON value to a JSON value |
| Identity | `id@version`. The version is the function's own and rises when its behaviour changes, so that a template's result is reproducible |
| Rules | Deterministic: the same input and the same reference data give the same output. Pure: no effect outside the return value; no network, no file, no model, no clock but the context's. Bounded: it declares a cost class (`constant`, `linear`, `heavy`) and a time limit |
| Reference data | A function may read a table dataset of the tenant through the context (`lookup.reference` does). The dataset's active generation is part of the cache key of whatever used the function |
| Failure | A function that throws or times out fails its step by the step's own rule (`onInvalid` for an extraction; a warning for `apply`) |
| Where used | `apply` on a stage; `map`, `validate` and `tools` of an extraction; a retrieval template's `postprocess` on passages (for instance `text.redact`) |

| Function | Input → output | Lifted from |
|---|---|---|
| `dates.normalise@1` | A date expression and a reference date → an ISO range with granularity | `DateNormalizer` |
| `entities.resolve@1` | A name and a type → the canonical entity's key | `EntityResolver` |
| `text.normalise@1` | Text → text in one Unicode form, width, case and whitespace | `QueryNormalizer` |
| `text.split@1` | Text and delimiters → parts | `DelimiterSplitter` |
| `headings.detect@1` | Paragraphs → heading levels, by rule sets | `HeadingDetection` |
| `table.infer-types@1` | Rows → a type for each column | The table chunker |
| `cluster.threshold@1` | Vectors, a threshold and a ratio → groups | `ThresholdClusterer` |
| `tags.infer@1` | Text and a tag-source dataset → weighted tags | `TagInference` |
| `json.validate@1` | A value and a schema → findings | `JsonSchemaChecker` |
| `text.redact@1` | Text and pattern names → text with matches masked | `PatternRedaction` |
| `lookup.reference@1` | A value, a table dataset and a column → the matching row | New |
| `ids.hash@1` | Parts → a stable short identifier | `Chunk.ComputeId` |

The code each was lifted from then calls the function, so that there is one implementation.

## 10. The catalogue

What a tool needs to build a template without prior knowledge of the deployment.

| Route | Lists |
|---|---|
| `GET /catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers` | Each plugin: identifier, name, description, the JSON Schema of its options, what it supports (formats, scopes, isolation) |
| `GET /catalog/functions` | Each function: `id@version`, summary, both schemas, cost class |
| `GET /catalog/strategies` | Each strategy: identifier, the schema of its section, what it requires, and whether it is available in this host and why not |
| `GET /catalog/templates` | The built-in templates, and the JSON Schema of each template kind |
| `GET /catalog/capabilities` | What the host supplies: agentic retrieval, a script runner, a web search provider, a reranker, a scanner |

Each answer carries an entity tag that changes when the set of loaded plugins does.

## 11. Domain ontologies

*Added on 2026-12-26 (RAG-ONT-1 to RAG-ONT-6).* An ontology is a template of the kind `ontology`. It is the vocabulary of a domain: the entity types a graph may hold, the relation types that may join them, and the attributes each entity type carries. It does no work by itself; an extraction template with the target `graph` names it, and so does a compilation template's graph and communities compilers.

```yaml
template: prism.rag/1.0
kind: ontology
name: supplier-contracts
extends: builtin/organisation@1
entityTypes:
  - name: Supplier
    description: A company that supplies goods or services under a contract
    aliases: [vendor, contractor]
    attributes:
      - { name: registrationNumber, type: string, normalise: text.normalise@1 }
  - name: Contract
    attributes:
      - { name: effectiveDate, type: date, normalise: dates.normalise@1 }
      - { name: value, type: number }
relationTypes:
  - { name: PARTY_TO, from: [Supplier, Organisation], to: [Contract] }
  - { name: SUPERSEDES, from: [Contract], to: [Contract] }
rules:
  unknownEntityType: map-or-drop        # map by alias, else drop and count; or "keep-as-other"
  unknownRelationType: drop
```

| Topic | Design |
|---|---|
| Use in extraction | The extract stage puts the ontology's types, descriptions and examples into the prompt before the skill's instructions, and narrows `output.schema` so that `type` is an enumeration of the declared names. After the call, a type is matched to a declared one by name, then by alias, case-insensitively; what matches nothing follows `rules` |
| Use in compilation | The graph compiler keeps only relations whose end types the relation type allows. Attributes with a `normalise` function are passed through it. The communities compiler and the graph strategy may be limited to a list of entity types |
| Identity | An ontology is pinned by the templates that name it, like any reference, so a new version changes nothing until it is rolled out: `POST /templates/ontology/{name}:roll-out` publishes again the tenant templates that pin an older version (extraction and compilation, then the ingestion templates that name the compilation, and templates extending them), pins the datasets that use them again and has them ingest the changed documents again. A new version of an ontology is a new compilation configuration, so the compile backlog recompiles only what rests on it |
| Built-in | `builtin/general@1` (person, organisation, place, event, concept, product, document), `builtin/organisation@1`, `builtin/legal@1`, `builtin/biomedical@1` |

## 12. Profiles: RAG architectures as templates

*Added on 2026-12-26 (RAG-PRF-1 to RAG-PRF-7).* A profile is a template of the kind `profile`. It names a whole architecture by reference, and declares the parameters a user may set when applying it. It is how Prism AI Studio offers "start from GraphRAG" without knowing what GraphRAG is made of.

```yaml
template: prism.rag/1.0
kind: profile
name: builtin/graph
architecture: graph
summary: Entities and relations under an ontology, communities, and graph retrieval in local and global mode
requires: [Graph, Communities]
parameters:                     # a JSON Schema; a user interface renders it as a form
  type: object
  properties:
    ontology:   { type: string, default: builtin/general@1, x-prism-ref: ontology }
    chatModel:  { type: string, x-prism-ref: model }
    graphMode:  { enum: [local, global, mixed], default: mixed }
ingestion: [builtin/general@1]
ontology: "{{ontology}}"
extraction: [builtin/entities-and-relations@1]
compilation: builtin/graph@1
retrieval: builtin/graph@1
bindings:                       # where each parameter is written in the templates the profile creates
  chatModel: [ "retrieval:/answer/model", "extraction:/model" ]
  graphMode: [ "retrieval:/graph/mode" ]
```

| Topic | Design |
|---|---|
| Applying | `POST /datasets/{id}:apply-profile` with the profile's reference and parameter values. The engine validates the values against `parameters`, and for each template whose bound values differ from the profile's own creates a tenant template that extends it, named `<profile>-<kind>-<hash>` (the hash of the template and its values, so the same values give the same template). The compilation is given the profile's ontology and extraction, and each ingestion template names the compilation in `stages.compile`, so a dataset compiles what its profile builds. Then it pins the ingestion templates on the dataset and records on the dataset the profile and its retrieval template, which a retrieval or an answer over the dataset takes when the request names neither a template nor a strategy. `dryRun` returns the plan without writing |
| Extending | A tenant's profile extends a built-in one; it may replace any reference or any parameter's default |
| Built-in | `builtin/naive`, `builtin/hybrid`, `builtin/graph`, `builtin/corrective`, `builtin/agentic`, `builtin/structured`, `builtin/wiki` |
| Catalogue | `GET /catalog/profiles`: each profile with its parameters, its requirements and whether this deployment meets them (an agentic profile without `IAgenticRetriever` is listed as unavailable, with the reason) |
| For Prism AI Studio | The catalogue, the template, skill and profile routes, `templates:test` and the graph and evaluation routes are the whole surface Studio's context designer needs. Studio stores no knowledge configuration of its own |
