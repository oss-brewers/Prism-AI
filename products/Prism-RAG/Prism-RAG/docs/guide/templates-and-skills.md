# Templates and skills

**Level:** Intermediate → Advanced · **Status:** Built (phase C4, with ontologies and profiles in C5.10); applying a profile wires its compilation and records its retrieval template on the dataset; its component tests ran in C7.4 and pass (C6 record)

## In short

How Prism-RAG treats a kind of content is not code and not a screen: it is a **template**, a short declarative document in YAML or JSON. An ingestion template says how a document is parsed, chunked, enriched, extracted from and indexed. An extraction template says what a model pulls out of it and into what shape. A compilation template says what is built over a whole dataset. A retrieval template says how a question is answered. Templates are versioned, inherit from one another, are validated before they are published, and can be tried on a sample before any dataset uses them.

A template that asks a model to do something names a **skill**: a folder with a `SKILL.md` of instructions and the files they refer to. The template carries the shape of the result and the **supporting functions** that clean it (normalise a date, resolve an entity, validate against a schema). So a template author writes the *what*, a skill author the *how*, and neither writes code.

Two more kinds sit above the others. An **ontology** is the vocabulary of a domain: the entity and relation types a knowledge graph may hold. A **profile** is a whole RAG architecture (naive, hybrid, graph, corrective, agentic, structured or wiki) named by reference, with a few parameters a user may set; applying it to a dataset pins its ingestion templates and gives back the retrieval template to ask with. See [Ontologies](#ontologies) and [Profiles and RAG architectures](#profiles-and-rag-architectures).

Prism AI Studio offers forms over these same documents; everything on this page is also an API call.

## Key ideas

| Idea | What it means |
|---|---|
| **Kind** | `ingestion`, `extraction`, `compilation`, `retrieval`, `ontology` (a domain's entity and relation types) or `profile` (a whole RAG architecture with parameters) |
| **Draft and version** | A template has one draft, which you save as often as you like, and published versions numbered 1, 2, 3… A published version never changes |
| **Identity** | The SHA-256 of the resolved document, without its name, description and labels. Two templates that behave the same have the same identity; caches key on it |
| **Reference** | `name` (the current version), `name@3`, `name@sha256:…`, or `builtin/name@1` for a built-in. A published version stores every reference it makes pinned to an identity, so a new version of what it names does not change it |
| **Inheritance** | `extends` names one parent of the same kind; the child's members replace the parent's, objects merge, lists replace, and `null` removes |
| **Pin** | A dataset pins an ordered list of ingestion templates; each document takes the first whose `match` accepts it |
| **Skill** | A versioned folder: `SKILL.md` with front matter, resources, optional scripts. Its version is the hash of its files |
| **Function** | A deterministic, side-effect-free operation from the function catalogue, named with its version (`dates.normalise@1`) |
| **Finding** | What validation says about a document: a code (`TPL-…`), a severity, a JSON Pointer into what you wrote, a message and often a fix |

## The built-in templates

Every deployment has the same built-in templates, read with `GET /rag/v1/templates?kind=…` and `GET /rag/v1/templates/{kind}/builtin/{name}`. A built-in version number means the same everywhere: `builtin/paper@1` is one document in every installation.

| Kind | Built-in |
|---|---|
| Ingestion | `general` (the default), `one`, `book`, `paper`, `laws`, `manual`, `presentation`, `qa`, `table`, `picture`, `email`, `audio`, `enriched` |
| Extraction | `metadata-fields`, `entities-and-relations`, `claims`, `timeline-events`, `memory-items` |
| Compilation | `standard`, `graph`, `wiki` |
| Retrieval | `naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki` |
| Ontology | `general`, `organisation`, `legal`, `biomedical` |
| Profile | `naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki` |

The built-in skills are `claims`, `community-report`, `document-summary`, `entities-and-relations`, `keywords`, `memory-items`, `metadata-fields`, `questions`, `summary`, `tags` and `timeline-events`, read as `builtin/<name>`.

`builtin/general` is the simplest ingestion template, and a good first parent:

```yaml
template: prism.rag/1.0
kind: ingestion
name: builtin/general
description: "Splits any document into chunks of about the chosen size, at the delimiters, keeping tables and figures whole."
stages:
  parse: { parser: auto }
  chunk: { chunker: token, chunkSize: 512, overlapPercent: 0, delimiters: "\n。！？.!?" }
  embed: { fields: [text], filenameWeight: 0.1 }
  index: {}
```

## Writing an ingestion template

Every template starts with the same head: `template: prism.rag/1.0`, `kind`, `name`, an optional `description` (2,000 characters at most), `extends` and free `labels`. An ingestion template then has:

| Member | What it sets |
|---|---|
| `match` | Which documents it takes: `mediaTypes` (`application/pdf`, `image/*`), `path` (a glob over folder and name; `**` crosses folders), `metadata` (`all` or `any` of `{ key, operator, value }`) |
| `stages.parse` | `parser` (a plugin id, or `auto`), `isolation`, and the parser's options |
| `stages.chunk` | `chunker` and its options; `apply`, functions run on each chunk's text |
| `stages.enrich` | A list of enrichers, each `{ enricher, skill?, required?, model?, … }`: keywords, questions, summaries, tags, metadata |
| `stages.extract` | References to extraction templates |
| `stages.compile` | A reference to a compilation template |
| `stages.embed` | `fields` embedded (`indexText`, `text`, `questions`, `summary`, `keywords`) and `filenameWeight` (0 to 1) |
| `stages.index` | `batchSize`; `rowProjection` for a table template |
| `models` | `chat`, `embedding`, `vision`: model targets (`route:<name>`, `default:<kind>` or `connection/model`) |
| `budgets` | `pages`, `images`, `tokens`, `minutes` for one run; what exceeds one is skipped with a warning |

After inheritance, an ingestion template must have `parse`, `chunk`, `embed` and `index`. A template for supplier contracts in PDF, which keeps everything of `builtin/paper` and adds an extraction:

```yaml
template: prism.rag/1.0
kind: ingestion
name: supplier-contracts
description: Supplier contracts in PDF, with their terms extracted as metadata.
extends: builtin/paper@1
match:
  mediaTypes: [application/pdf]
  path: "contracts/**"
stages:
  extract: [contract-terms]
budgets: { pages: 400, tokens: 200000 }
```

## Writing an extraction template

An extraction template asks a model for structured output and says where it goes.

| Member | What it sets |
|---|---|
| `scope` | What one call reads: `chunk`, `document`, `dataset` or `message` (an ingestion template may name only the first two) |
| `skill` or `instructions` | The skill that tells the model what to do, or short inline instructions (8,000 characters at most); one of them, not both |
| `input` | `select` (`all`, `spread`, `first`, `outline`, `search`), `chunks`, `kinds`, `query` for `search`, `maxTokens` |
| `output.target` | Where the result goes: `metadata` (the document's fields), `record` (new searchable records of kind `x_<kind>`), `graph` (entities and relations for the graph compiler), `claims` (statements with a verbatim quote), `memory`, or `artifact:<kind>` |
| `output.schema` | A JSON Schema (draft 2020-12) restricted to what structured output supports; its descriptions are read by the model |
| `map` | A field path to the functions applied to it, in order |
| `tools` | Functions the model may call while it works (16 at most), each deterministic and without effect |
| `validate` | Functions run over the whole result |
| `onInvalid` | `repair-once`, `drop` or `fail` |
| `model`, `limits`, `required` | A model target; `rounds` (0 to 5), `maxOutputTokens`, `timeoutSeconds`; whether a failure fails the stage |

```yaml
template: prism.rag/1.0
kind: extraction
name: contract-terms
description: The parties, dates and notice period of a contract.
scope: document
skill: contract-review
input: { select: outline }
output:
  target: metadata
  schema:
    type: object
    properties:
      parties: { type: array, items: { type: string }, description: "The legal names of the parties" }
      effectiveDate: { type: string, description: "When the contract takes effect, as written" }
      noticePeriodDays: { type: integer, description: "The notice period for termination, in days" }
    required: [parties]
map:
  effectiveDate: dates.normalise@1
  "parties[]": entities.resolve@1
validate: [json.validate@1]
onInvalid: repair-once
model: route:extraction
```

What a document says can never come before what the template says: the prompt is assembled in a fixed order, the skill's instructions in the system role, the content after them, marked as data. Each result is cached by the selected content, the template's identity and the resolved model, so running the same document again costs nothing.

### Supporting functions

`GET /rag/v1/catalog/functions` lists the functions a template may name, with their input and output schemas. The built-in pack (`functions.builtin`):

| Function | Does |
|---|---|
| `dates.normalise@1` | A date expression to an ISO 8601 range, relative to the run's start |
| `entities.resolve@1` | A name to the dataset's canonical entity, or the normalised name |
| `text.normalise@1`, `text.split@1`, `text.redact@1` | Normalise text; split it at delimiters; mask e-mail addresses, telephone numbers, card numbers, IBANs, IP addresses and the tenant's own patterns |
| `headings.detect@1`, `table.infer-types@1` | Heading levels of paragraphs; column types of a table |
| `cluster.threshold@1`, `tags.infer@1` | Group vectors by similarity; tags from the nearest tagged examples of a tag set |
| `json.validate@1` | Findings of a value against a schema |
| `lookup.reference@1` | A value looked up in a table dataset |
| `ids.hash@1` | A stable identifier from parts |

A function calls no model, reads no clock and touches no network: `TCK-FUNCTION` holds every function to it. That is why a model may be allowed to call one.

## Compilation, retrieval, ontology and profile templates

| Kind | Members | Example |
|---|---|---|
| Compilation | `compilers`: a list of `{ compiler, scope, … }` (trees, page indexes, wikis, timelines, the graph and its communities); `model`; `quietPeriodSeconds` | `builtin/graph` builds the entity graph and its community reports |
| Retrieval | `strategy`, `datasets` and `fallbackDatasets`, `settings` (the retrieval settings), a section named after the strategy, `answer` (`model`, `instructions`, `citations`, `emptyResponse`, `historyTurns`…), `postprocess`, `limits` | [Retrieval strategies](retrieval-strategies.md) |
| Ontology | `entityTypes` (name, description, aliases, examples, typed attributes with a `normalise` function), `relationTypes` (name, `from`, `to`, `symmetric`), `rules` for unknown types | `builtin/legal` names parties, agreements, clauses, courts and what joins them; see [Ontologies](#ontologies) |
| Profile | `architecture`, `summary`, `requires`, `parameters` (a JSON Schema of what a user may set), the templates of the architecture, and `bindings` from each parameter to the places it is written | `builtin/graph` names the `builtin/graph` compilation and retrieval templates with an ontology parameter; see [Profiles and RAG architectures](#profiles-and-rag-architectures) |

A request that names a retrieval template may only narrow it: a lower `topN`, a higher threshold, a subset of datasets. Anything wider is refused with `retrieval.template_widened`.

## Ontologies

An ontology is a template of the kind `ontology`: the vocabulary of a domain. It lists the **entity types** a knowledge graph may hold, the **relation types** that may join them (and between which types), and the **attributes** each entity type carries. It does no work by itself. A graph extraction template names it in its `ontology` member, or a compilation template names it in the `ontology` option of its `compilation.graph` compiler; from then on the model is told the types, its output is held to them, and what does not fit is mapped, dropped or kept by the ontology's `rules`.

Without an ontology, a graph holds whatever types the model invents ("Company", "company", "Firm", "Vendor"…), and relations between any two of them. With one, a contract corpus gets `Party`, `Agreement`, `Clause` and `PARTY_TO`, and nothing else.

### An ontology, as shipped

`builtin/general@1`, the base the other built-in ontologies build on (shortened here; read it whole with `GET /rag/v1/templates/ontology/builtin/general`):

```yaml
template: prism.rag/1.0
kind: ontology
name: builtin/general
description: A general vocabulary for documents of any domain. The base the specialised ontologies extend.
entityTypes:
  - name: Person
    description: A named human being
    aliases: [individual, people, human]
    attributes:
      - { name: role, type: string, description: 'Their role or title, as the text gives it' }
  - name: Organisation
    description: A company, institution, agency, team or other named group
    aliases: [organization, company, institution, agency, group, firm]
  - name: Event
    description: Something that happened or will happen at a time
    aliases: [incident, meeting, occurrence]
    attributes:
      - { name: date, type: date, normalise: dates.normalise@1 }
  # … Place, Concept, Product and Document
relationTypes:
  - { name: WORKS_FOR, description: 'A person is employed by or works for an organisation', from: [Person], to: [Organisation] }
  - { name: PARTICIPATED_IN, description: 'A person or organisation took part in an event', from: [Person, Organisation], to: [Event] }
  # … MEMBER_OF, LOCATED_IN, PRODUCES, AUTHORED, MENTIONS
  - name: RELATED_TO
    description: A general relation the other types do not cover
    from: [Person, Organisation, Place, Event, Concept, Product, Document]
    to: [Person, Organisation, Place, Event, Concept, Product, Document]
    symmetric: true
rules:
  unknownEntityType: map-or-drop
  unknownRelationType: drop
```

An ontology of your own usually extends a built-in one and adds the types of its domain. For supplier contracts:

```yaml
template: prism.rag/1.0
kind: ontology
name: supplier-contracts
extends: builtin/organisation@1
entityTypes:
  - name: Supplier
    description: A company that supplies goods or services under a contract
    aliases: [vendor, contractor]
  - name: Contract
    description: A supply contract, framework agreement or order
    attributes:
      - { name: effectiveDate, type: date, normalise: dates.normalise@1 }
      - { name: value, type: number }
relationTypes:
  - { name: PARTY_TO, from: [Supplier, Organisation], to: [Contract] }
  - { name: SUPERSEDES, from: [Contract], to: [Contract] }
rules:
  unknownEntityType: keep-as-other
```

Inheritance works differently for an ontology than for other kinds: `entityTypes` and `relationTypes` are **merged by name**, not replaced. A child's entry replaces the parent's entry of the same name, and the child's other entries come after the parent's. So `supplier-contracts` keeps every type of `builtin/organisation` (which itself keeps those of `builtin/general`) and adds two. Every other member follows the usual rules of `extends`.

### The members

| Member | Rule |
|---|---|
| `template`, `kind`, `name`, `description`, `extends`, `labels` | The head every template has. `name` matches `^(builtin/)?[a-z][a-z0-9._-]{0,99}$` |
| `entityTypes` | At most 200. Each `{ name, description?, aliases?, examples?, attributes? }` |
| `entityTypes[].name` | Required; matches `^[A-Z][A-Za-z0-9_]{0,63}$` (`Supplier`, `LegalEntity`) |
| `entityTypes[].description` | At most 1,000 characters; the model reads it |
| `entityTypes[].aliases` | Other names a model may give the type, each at most 100 characters; used to map a type the model wrote to a declared one |
| `entityTypes[].examples` | At most 10, each at most 200 characters; given to the model under the type |
| `entityTypes[].attributes` | Each `{ name, type, description?, normalise? }`: `name` matches `^[a-z][A-Za-z0-9_]{0,63}$`; `type` is `string`, `number`, `integer`, `boolean` or `date`; `description` at most 500 characters; `normalise` a function reference `id@version` from the [function catalogue](#supporting-functions) |
| `relationTypes` | At most 300. Each `{ name, description?, from, to, symmetric? }` |
| `relationTypes[].name` | Required; matches `^[A-Z][A-Z0-9_]{0,63}$` (`PARTY_TO`) |
| `relationTypes[].from`, `to` | Required, at least one each: the entity types the relation may start at and end at |
| `relationTypes[].symmetric` | `true` when the relation holds both ways; it is then also allowed from a `to` type to a `from` type |
| `rules.unknownEntityType` | What happens to an entity whose type is neither a declared name nor an alias (below). Default `map-or-drop` |
| `rules.unknownRelationType` | What happens to a relation whose type is not declared. Default `drop` |

| `rules` value | Effect |
|---|---|
| `unknownEntityType: map-or-drop` | Map the type to a declared one by alias; if none matches, drop the entity and count it |
| `unknownEntityType: keep-as-other` | Map by alias; if none matches, keep the entity under the type `Other` (which the model is then also allowed to write) |
| `unknownEntityType: fail` | Fail the extraction |
| `unknownRelationType: drop` | Drop the relation and count it |
| `unknownRelationType: keep` | Keep it under the type the model wrote (the model is then not held to the declared relation names) |
| `unknownRelationType: fail` | Fail the extraction |

Validation adds three rules of the kind: `TPL-641` (type names are unique, aliases included, ignoring case and punctuation; every `from` and `to` names a declared entity type; no relation is declared twice), `TPL-642` (an attribute's type is one of the five, and its `normalise` function accepts that type; a `date` is passed as a string) and, on an extraction template, `TPL-643` (only an extraction whose `output.target` is `graph` may name an ontology).

### What an ontology does to an extraction

When a graph extraction runs under an ontology ([`ExtractionRunner`](../../src/Modules/Templates/PrismRag.Templates/Extraction/ExtractionRunner.cs), [`OntologyModel`](../../src/Modules/Templates/PrismRag.Templates.Contracts/Ontology.cs)):

1. **The prompt.** Before the skill's instructions, the model gets a block that starts "Use only these entity types:" and lists each type with its description, examples and attributes, then "Use only these relation types, between the entity types given:" with each relation as `PARTY_TO (Supplier | Organisation -> Contract)`, marked "both ways" when symmetric.
2. **The schema.** The template's `output.schema` is narrowed so that `entities[].type` is an enumeration of the declared entity names (plus `Other` under `keep-as-other`) and `relations[].type` an enumeration of the declared relation names (unless the ontology declares none, or `unknownRelationType` is `keep`). Structured output then keeps the model to them.
3. **Classification.** After the call, each entity's type is matched to a declared name ignoring case, then to an alias, then to a name ignoring spaces and separators; what matches nothing follows `rules.unknownEntityType`. An attribute the result gives that has a `normalise` function is passed through it; if the function fails, the value is kept as written with the warning `ontology.attribute`.
4. **Relations.** A relation is kept only when its type is declared and allows the classified types of its two ends (either way round for a symmetric one). A declared relation between types it does not allow is dropped whatever the rules say; so is a relation one of whose ends was dropped. An undeclared relation follows `rules.unknownRelationType`.

Each dropped item adds an `ontology.dropped` warning to the run ("The relation 'OWNS' from Clause to Party was dropped: the ontology does not allow it between them."), and the run counts how many types were mapped and how many items dropped. The graph compiler then holds only the ontology's types. A `compilation.graph` compiler's `ontology` option takes precedence over the ontology of the extraction template it runs; on a host that gives the compiler no extraction service, the option cannot be applied, and the compiler warns `compilation.ontology-unavailable` and uses the `entityTypes` of its settings instead.

Two ways to put an ontology to work, both extending a built-in template:

```yaml
template: prism.rag/1.0
kind: extraction
name: contract-graph
extends: builtin/entities-and-relations@1
ontology: supplier-contracts
```

```yaml
template: prism.rag/1.0
kind: compilation
name: contracts-graph
extends: builtin/graph@1
compilers:                      # a list replaces the parent's, so it is written whole
  - compiler: compilation.graph
    scope: dataset
    extraction: builtin/entities-and-relations@1
    ontology: supplier-contracts
```

The compilation template runs for a dataset when the dataset's pinned ingestion template names it in `stages.compile` ([Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md)).

### New versions of an ontology

An ontology is pinned like any other reference: when a template that names `supplier-contracts` is published, the reference is stored pinned to the ontology's identity. Publishing a new version of the ontology therefore changes nothing that already uses it, until you **roll it out**:

```sh
curl -s -X POST "$PRISM_RAG_URL/rag/v1/templates/ontology/supplier-contracts:roll-out" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d '{ "dryRun": true }'
```

```json
{ "ontology": "supplier-contracts@2", "dryRun": true,
  "templates": [
    { "kind": "compilation", "name": "supplier-graph", "fromVersion": 1, "toVersion": null, "problem": null },
    { "kind": "ingestion", "name": "supplier-docs", "fromVersion": 1, "toVersion": null, "problem": null } ],
  "datasets": [
    { "datasetId": "…", "pins": [ "supplier-docs@2" ], "affectedDocuments": null, "reapplyRequested": false, "problem": null } ] }
```

A roll-out carries one version of the ontology forward (`version`, its current version when not given). Round by round it publishes again your templates whose latest version pins an older version of it, or of a template the roll-out published again: the extraction and compilation templates that name the ontology, then the ingestion templates that name that compilation in `stages.compile`, and templates that extend any of them. Each new version has only those references moved; a draft you were writing is kept. It then pins the datasets that pinned one of those ingestion templates to the new version and, unless `"reapply": false`, has each dataset whose documents' configuration changed ingest them again, so the compile backlog recompiles what rests on the ontology. Extraction results are cached by the content, the template, the model and the ontology's identity, so the documents are extracted again under the new types, while stages whose inputs did not change are skipped. A dry run writes nothing.

A template that cannot be published again is listed with its `problem`, and a dataset you may not edit is left as it was, with its `problem`. Built-in templates are not changed: a tenant template that extends one, such as the compilation applying `builtin/graph` makes, takes the new reference in its own document. The route needs the edit right on templates; each dataset needs the edit right on it.

### The built-in ontologies

| Ontology | Entity types | Relation types |
|---|---|---|
| `builtin/general@1` | `Person`, `Organisation`, `Place`, `Event`, `Concept`, `Product`, `Document` | `WORKS_FOR`, `MEMBER_OF`, `LOCATED_IN`, `PARTICIPATED_IN`, `PRODUCES`, `AUTHORED`, `MENTIONS`, `RELATED_TO` (symmetric) |
| `builtin/organisation@1` (extends `builtin/general@1`) | Adds `Team`, `Project`, `Decision`, `Policy`, `System`; redefines `Person`, `Organisation`, `Product`, `Document` for an organisation's own documents | Redefines `MEMBER_OF` (a person of a team); adds `LEADS`, `REPORTS_TO`, `OWNS`, `WORKS_ON`, `DECIDED`, `AFFECTS`, `DEPENDS_ON`, `CONTRACTS_WITH` (symmetric), `DESCRIBES` |
| `builtin/legal@1` | `Party`, `Agreement`, `Clause`, `Obligation`, `Right`, `Legislation`, `Case`, `Court`, `Jurisdiction` | `PARTY_TO`, `CONTAINS`, `IMPOSES`, `GRANTS`, `OWED_BY`, `HELD_BY`, `AMENDS`, `SUPERSEDES`, `GOVERNED_BY`, `DECIDED_BY`, `CITES` |
| `builtin/biomedical@1` | `Disease`, `Drug`, `Gene`, `Symptom`, `Trial`, `Outcome`, `Organism`, `Procedure` | `TREATS`, `CAUSES`, `ASSOCIATED_WITH` (symmetric), `TARGETS`, `INTERACTS_WITH` (symmetric), `STUDIED_IN`, `MEASURED`, `CONTRAINDICATED_FOR` |

`builtin/general` states its rules (`map-or-drop`, `drop`); the others take the same values as defaults. The files are under [`Builtin/templates/ontology`](../../src/Modules/Templates/PrismRag.Templates/Builtin/templates/ontology/).

`GET /rag/v1/catalog/ontologies` lists the ontologies a template may name: the built-in ones and the current version of each of the tenant's, each with its reference, identity, description, whether it is built in, its entity types (name, description, aliases and attribute names) and its relation types (name, `from`, `to`, `symmetric`). A designer uses it to fill an ontology picker; `prism-rag template list --kind ontology` lists them from a terminal.

## Profiles and RAG architectures

A profile is a template of the kind `profile`. It names a whole RAG architecture **by reference** (the ingestion templates, an ontology, extraction templates, a compilation template and a retrieval template) and declares, as a JSON Schema, the few **parameters** a user may set when applying it. It is how a designer offers "start from GraphRAG" without knowing what GraphRAG is made of: it reads the catalogue, renders each profile's parameters as a form, and applies the one chosen to a dataset in one call.

### A profile, as shipped

`builtin/graph@1`:

```yaml
template: prism.rag/1.0
kind: profile
name: builtin/graph
architecture: graph
description: GraphRAG - entities and relations under a domain ontology, communities with reports, and graph retrieval in local, global or mixed mode.
summary: Knowledge graph under an ontology; local and global graph retrieval.
requires: [Graph, Communities]
parameters:
  type: object
  properties:
    chatModel: { type: string, description: "The model that writes answers; the deployment's default when empty", x-prism-ref: model }
    topK: { type: integer, minimum: 1, maximum: 100, default: 8, description: 'Passages an answer is written from' }
    ontology: { type: string, default: builtin/general@1, description: 'The domain ontology the graph is built in', x-prism-ref: ontology }
    graphMode: { enum: [local, global, mixed], default: mixed, description: 'Local follows entities; global reads community reports' }
    extractionModel: { type: string, description: 'The model that extracts entities and relations', x-prism-ref: model }
ingestion: [builtin/general@1]
ontology: '{{ontology}}'
extraction: [builtin/entities-and-relations@1]
compilation: builtin/graph@1
retrieval: builtin/graph@1
bindings:
  chatModel: ['retrieval:/answer/model']
  topK: ['retrieval:/settings/topN']
  graphMode: ['retrieval:/graph/mode']
  extractionModel: ['extraction:/model']
```

| Member | Rule |
|---|---|
| `architecture` | `naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki` or `custom` (the default) |
| `summary` | A line for a card in a gallery, at most 500 characters |
| `requires` | What the datasets and the host must offer: `Graph`, `Communities`, `GraderModel`, `HostRetriever`, `RowProjection`, `WebSearch` |
| `parameters` | A JSON Schema of an object. A property may carry `x-prism-ref` (`model`, `ontology`, `skill`, `template:<kind>`, `dataset`) so that a form offers the right picker |
| `ingestion` | Ingestion template references, in pin order; at least one |
| `ontology`, `compilation`, `retrieval` | Template references; `retrieval` is required. A reference may be `{{parameter}}`, replaced by the parameter's value |
| `extraction` | Extraction template references |
| `bindings` | For each parameter, the places its value is written: `<kind>:<JSON Pointer>` into the template of that kind the profile names, such as `retrieval:/settings/topN` |

Validation adds `TPL-651` (the parameters are an object schema, and each default is valid against its property), `TPL-652` (every `{{placeholder}}` and every binding names a declared parameter, and each binding has the form `<kind>:<JSON Pointer>`) and `TPL-653` (at least one ingestion template, and a retrieval template). A profile of your own `extends` a built-in one, and may replace any reference or any parameter's default.

### Parameters and bindings

Applying a profile ([`ProfileApplier`](../../src/Modules/Templates/PrismRag.Templates/Application/ProfileApplier.cs), [`ProfileModel`](../../src/Modules/Templates/PrismRag.Templates.Contracts/Profile.cs)) works in four steps:

1. **Check the values.** Each value given is checked against its property: its `type`, `enum`, `minimum`, `maximum` and `maxLength`. A parameter the profile does not declare, a value out of range, or a missing `required` parameter without a default is refused with `422` and findings of the code `profile.parameters_invalid`, each pointing at the parameter (`/topK`: "'topK' must be at most 100."). A parameter left out takes its default.
2. **Substitute the references.** A `{{parameter}}` in a reference is replaced by the parameter's value, so `ontology: '{{ontology}}'` becomes `builtin/legal@1` when the user picks that.
3. **Write the values.** Only a value that **differs from its default** is written. For each template a changed value is bound to, applying publishes a tenant template that `extends` the profile's template and holds the values at their pointers. Its name is `<profile>-<kind>-<hash>`, such as `hybrid-retrieval-<hash>`, where the hash is of the template's reference and its values: the same values give the same name and the same document, so applying the same profile twice publishes nothing new. The name does not contain the dataset, so two datasets set up with the same values share the template. A template no changed value touches is used as it is, so applying a built-in profile with its defaults creates no template at all.
4. **Pin and answer.** The profile's ingestion templates (the tenant ones, where a value changed them) become the dataset's ingestion pins, in order, replacing the ones it had. The answer names the retrieval template to ask with. A dataset has no default retrieval template, so the caller keeps that reference and sends it as `template` in `POST /rag/v1/retrieval` and `POST /rag/v1/answers`.

A built-in profile may be named without a version (`builtin/graph`); it means its latest version. A name that is not a built-in profile answers `404 template.not_found`.

### Applying a profile

```sh
curl -s -X POST "$PRISM_RAG_URL/rag/v1/datasets/$DATASET:apply-profile" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d '{ "profile": "builtin/hybrid", "parameters": { "topK": 5 }, "dryRun": true }'
```

```json
{ "profile": "builtin/hybrid", "dryRun": true,
  "templates": [
    { "kind": "ingestion", "reference": "builtin/general@1", "created": false, "overrides": {} },
    { "kind": "retrieval", "reference": "hybrid-retrieval-<hash>", "created": true, "overrides": { "/settings/topN": 5 } } ],
  "ingestionPins": [ "builtin/general@1" ],
  "affectedDocuments": null,
  "retrieval": "hybrid-retrieval-<hash>",
  "findings": [] }
```

A **dry run** checks the values and says which templates the profile would use (with a compilation, the ingestion templates it would make to name it), which it would publish (`created`) with which values (`overrides`, by pointer), the pins it would set and the retrieval template; it writes nothing, so `affectedDocuments` is `null`. Without `dryRun` it does it: the references then carry their version (`hybrid-retrieval-<hash>@1`), and `affectedDocuments` says how many documents' configuration the new pins change. Like any change of pins, applying a profile ingests nothing by itself: `POST /rag/v1/datasets/{id}/documents:reapply` ingests the changed documents again (`dryRun` only counts them).

The route takes the dataset's id and needs the edit right on the dataset (an `editor` grant, or `rag.knowledge.write`; an API key also needs the scope `datasets:write`); it is audited as `dataset.profile_applied`. **There is no `prism-rag` command for applying a profile**: call the route directly or through a client. `prism-rag template list --kind profile` lists the profiles, built-in and the tenant's.

### The built-in profiles

Every built-in profile has the parameters `chatModel` (the answer model, written at `retrieval:/answer/model`) and `topK` (passages an answer is written from, written at `retrieval:/settings/topN`); the table lists the others.

| Profile | Architecture it sets up | Ingestion | Ontology, extraction, compilation | Retrieval template and strategy | Other parameters | `requires` |
|---|---|---|---|---|---|---|
| `builtin/naive` | Naive RAG: vector search only, a baseline to measure the others against | `builtin/general@1` | — | `builtin/naive@1`: `hybrid` with `keywordWeight: 0`, so relevance is vector similarity alone; `topN` 6 | — | — |
| `builtin/hybrid` | Hybrid RAG: keyword and vector search fused and reranked; the default for most collections | `builtin/general@1` | — | `builtin/hybrid@1`: `hybrid`; `topN` 8 | `rerankModel` (`retrieval:/settings/rerankModel`) | — |
| `builtin/graph` | GraphRAG: entities and relations under an ontology, communities with reports, local and global graph retrieval | `builtin/general@1` | `{{ontology}}` (default `builtin/general@1`), `builtin/entities-and-relations@1`, `builtin/graph@1` | `builtin/graph@1`: `graph` in `mixed` mode, `share` 0.5, `depth` 1; `topN` 8 | `ontology`, `graphMode` (`retrieval:/graph/mode`), `extractionModel` (`extraction:/model`) | `Graph`, `Communities` |
| `builtin/corrective` | Corrective RAG: passages graded, the query rewritten when they fall short, the answer checked against its sources | `builtin/general@1` | — | `builtin/corrective@1`: `corrective` with 2 rounds, thresholds 0.7 and 0.3, no web search, citation check on; `topN` 8 | `graderModel` (`retrieval:/corrective/grader`), `maxRounds` 1 to 3 (`retrieval:/corrective/maxRounds`) | `GraderModel` |
| `builtin/agentic` | Agentic RAG: an agent of the host plans its own searches over the retrieval toolset | `builtin/general@1` | `builtin/standard@1` | `builtin/agentic@1`: `agentic` with effort `medium`; `topN` 10 | `effort` (`retrieval:/agentic/effort`) | `HostRetriever` |
| `builtin/structured` | Structured RAG: spreadsheets and CSV files as row-projected tables asked in SQL, hybrid as the fallback | `builtin/table@1` | — | `builtin/structured@1`: `sql`, falling back to `hybrid`; `topN` 8 | `chatModel` is also the model that translates the question into SQL (`retrieval:/settings/queryModel`) | `RowProjection` |
| `builtin/wiki` | A compiled wiki: topic pages written from the documents, searched beside the chunks | `builtin/general@1` | `builtin/wiki@1` | `builtin/wiki@1`: `hybrid` over chunks and the compiled pages (records of kind `wiki`); `topN` 8 | — | — |

The strategies themselves are described in [Retrieval strategies](retrieval-strategies.md); the files are under [`Builtin/templates/profile`](../../src/Modules/Templates/PrismRag.Templates/Builtin/templates/profile/).

### When the catalogue marks a profile unavailable

`GET /rag/v1/catalog/profiles` lists the built-in profiles, each with `name`, `architecture`, `description`, `summary`, the JSON Schema of its `parameters`, `requires`, `available` and, when it is not, `unavailable` with the reason. A tenant's own profiles are listed by `GET /rag/v1/templates?kind=profile`. A profile is unavailable when:

- it requires `HostRetriever` and the host registered no agentic retriever ("It needs an agentic retriever from its host, and none is registered in this deployment."). This is why `builtin/agentic` is unavailable outside a host such as the suite's, where Prism-Agents supplies one;
- it requires `WebSearch` and no web search provider is loaded (no built-in profile requires it);
- the strategy of its built-in retrieval template is unavailable in this deployment.

What a profile needs of its datasets (`Graph`, `Communities`, `RowProjection`) and of the models (`GraderModel`) is listed, not checked: a graph profile is offered even before any graph exists, and the `graph` strategy answers as `hybrid` until one does. Every search provider has the entity fields a graph needs (C7.2), so no store makes a graph profile unavailable. The answer carries an `ETag`; a designer that sends it back in `If-None-Match` gets `304` while nothing loaded has changed.

### What applying a profile sets up

Applying a profile wires its templates together, as its architecture needs:

1. The ontology and the extraction templates are used, published as tenant templates when a parameter bound to them changed (the `extractionModel` of `builtin/graph`, for example).
2. The compilation template is given the profile's ontology and its first extraction template, in each compiler that names one (the graph compiler's `ontology` and `extraction`); when they differ from the template's own, a tenant compilation template is published with them. So `{ "ontology": "builtin/legal@1" }` builds the graph of `builtin/graph` under the legal ontology.
3. Each ingestion template the profile names is extended with `stages.compile` naming that compilation, published as a tenant template (`graph-ingestion-<hash>`), and pinned. A dataset compiles what its pinned ingestion template names, so `builtin/graph`, `builtin/wiki` and `builtin/agentic` build their graph, wiki or summary tree as documents are ingested again.
4. The dataset records the profile and its retrieval template, shown in its `settings` as `profile` and `retrievalTemplate`. A retrieval or an answer over the dataset that names neither a template nor a strategy takes that template; over several datasets it takes the one they share, and when they do not all have the same one, the request's own settings apply. A request that names a template or a strategy is unchanged; one that sets more than the template allows names another template or a strategy (the template's settings are narrowed, not widened). `PATCH /rag/v1/datasets/{id}` with `settings.retrievalTemplate` sets it without a profile.

The tenant templates are named by the profile, the kind and a hash of the template and its values (`graph-compilation-94c5f176d5`), so the same values give the same templates and applying twice publishes nothing new.

## The life cycle

| Step | Route | Command |
|---|---|---|
| Validate a document without saving it | `POST /rag/v1/templates:validate` with `{ "document": {…}, "stage": "publish" }` | `prism-rag template validate contract-terms.yaml` |
| Try it on a sample | `POST /rag/v1/templates:test` with the template (or a reference), a sample (text, or a file's content with its name and media type) and `stopAfter` | `prism-rag template test supplier-contracts.yaml --sample msa.pdf --stop-after extract --include chunks,items` |
| Save the draft | `PUT /rag/v1/templates/{kind}/{name}/draft` with `{ "baseHash": "…", "document": {…} }`; a draft changed meanwhile answers `template.draft_changed` with the current one | — |
| Publish | `POST /rag/v1/templates/{kind}/{name}:publish` with `{ "draftHash": "…", "notes": "…" }`; nothing changed answers the latest version, `unchanged` | `prism-rag template publish contract-terms.yaml --notes "First version"` |
| Roll back a bare reference | `POST …:set-current` with a version | — |
| Retire a version | `POST …:retire`: what pins it keeps it; nothing new may | `prism-rag template retire extraction contract-terms 1` |
| See what uses it | `GET /rag/v1/templates/{kind}/{name}/usage` | — |
| Compare versions | — | `prism-rag template diff extraction contract-terms 1 2` |
| Move between deployments | `POST /rag/v1/templates:export` and `:import`, an archive with the tenant templates and skills it names, pinned by identity | `prism-rag template export`, `template import` |

A draft is stored whatever validation finds. Publication refuses on any error. Validation runs in passes: form (`TPL-1xx`), inheritance (`TPL-2xx`), plugins (`TPL-3xx`), references (`TPL-4xx`), models (`TPL-5xx`; a model route that does not exist yet is only a warning in a draft), the rules of the kind (`TPL-6xx`), and bounds (`TPL-7xx`). Each finding points at the member you wrote, or at `/extends` when the fault is inherited.

A template test runs on the sample without touching a dataset: an ingestion template through the stage runner, an extraction alone on the sample's chunks, a retrieval template through retrieval with its trace. Its model use is recorded as a test, and a tenant may run 20 tests a minute on each API host. `prompts` in `include` is given only to a caller who may edit the template.

### Pinning templates on a dataset

```sh
curl -s -X PUT "$PRISM_RAG_URL/rag/v1/datasets/$DATASET/templates" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d '{ "templates": [ "supplier-contracts@1", "builtin/general@1" ] }'
```

The answer lists the pins, each with its version, identity and `match`, and `affectedDocuments`: how many documents' configuration changes. Every template must be an ingestion template, the last one must have no `match` (it takes whatever the others do not), and each must embed with the dataset's embedding model. A new pin applies to documents ingested afterwards; `POST /rag/v1/datasets/{id}/documents:reapply` ingests again the documents whose configuration changed (`dryRun` only counts them), and `prism-rag dataset templates set` and `prism-rag dataset reapply [--dry-run]` do the same from the command line. Stages whose inputs did not change are found and skipped, so a re-run costs only what changed.

## Writing a skill

A skill is a folder:

```
contract-review/
├── SKILL.md
├── reference/clause-types.md
└── scripts/normalise.py          (optional)
```

`SKILL.md` starts with front matter, then the instructions:

```markdown
---
name: contract-review
description: Reads a supplier contract and states its parties, dates and notice period.
license: Apache-2.0
---
Read the contract's outline and the passages given. State the legal names of the parties as written,
the date the contract takes effect, and the notice period for termination in days.
Use the clause names in reference/clause-types.md. If the contract does not say, leave the field out.
```

| Rule | Detail |
|---|---|
| Front matter | `name` (equal to the skill's name) and `description` are required; `license` and `compatibility` are optional |
| What reaches the model | The instructions, then each text resource the instructions mention by its relative path, in order of first mention, while they fit the token budget (4,000 by default). A resource nobody mentions is not included; a binary one never is |
| Placeholders | A built-in skill's `{{ … }}` placeholders are filled by the stage that uses it |
| Version | The SHA-256 of its files' paths and contents. The same files give the same version, so putting it twice changes nothing |
| Limits | 200 files, 20 MB in all, 1 MB for `SKILL.md`; paths of at most 400 characters, no `..` |
| Scripts | A template may use a script of its skill as a step (`apply: [ { script: scripts/normalise.py } ]`): one JSON value in on standard input, one out. Prism-RAG ships no runner: a host supplies one (`ISkillScriptRunner`, for example Prism-Agents over its sandbox), and validation refuses such a template where none is registered (`TPL-405`) |
| Trust | A skill is configuration, written only through the API by someone who may edit it. Ingestion never writes a skill |

Put a version with `PUT /rag/v1/skills/{name}/versions` (`multipart/form-data` with each file and its relative path, or a ZIP archive; an optional `label`), or with the command-line tool:

```sh
prism-rag skill push ./contract-review --label v1
prism-rag skill show contract-review
```

`GET /rag/v1/skills/{name}/versions/{version}/prompt?budget=4000` shows the exact prompt a template would get, with the resources included and those left out. A template names a skill as `contract-review` (its latest version), `contract-review@v1` (a label) or `contract-review@sha256:…`; publishing pins it to the hash. Skills are also served to any caller: `list_skills` and `read_skill` on the [MCP server](tools-and-mcp.md), so an agent can read the same instructions.

## Reference

| Route | Purpose |
|---|---|
| `GET /rag/v1/templates?kind=&search=` | The tenant's templates and the built-in ones |
| `GET /rag/v1/templates/{kind}/{name}`, `…/versions/{n}` (`?form=source` for the document as written) | A template, its draft and versions; one version, resolved |
| `PUT …/draft`; `POST …:publish`, `:retire`, `:restore`, `:set-current`; `GET …/usage` | The life cycle |
| `POST /rag/v1/templates:validate`, `:test`, `:export`, `:import` | Validation, tests, archives |
| `GET`, `PUT /rag/v1/datasets/{id}/templates`; `POST /rag/v1/datasets/{id}/documents:reapply` | A dataset's pins |
| `POST /rag/v1/datasets/{id}:apply-profile` | Apply a profile |
| `GET /rag/v1/catalog/templates`, `/functions`, `/strategies`, `/profiles`, `/ontologies`, `/capabilities`, `/chunkers`, `/enrichers`, `/compilers` | What may be named, with schemas |
| `GET /rag/v1/skills`; `PUT /rag/v1/skills/{name}/versions`; `GET …/versions/{version}`, `…/files/{path}`, `…/prompt` | Skills |

Templates may be sent and read as `application/yaml`. Publishing needs `rag.templates.publish` or the editor role on the template; reading a built-in needs only a credential of the tenant. Every route is listed in the [API reference](../reference/api.md).

## Related

- [Parsing and chunking](parsing-and-chunking.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Retrieval strategies](retrieval-strategies.md) · [Datasets and documents](datasets-and-documents.md)
- Design: [templates, skills and functions](../../../design/design/04-templates-skills-and-functions.md); low-level design [L04, the template engine](../../../design/low-level-design/L04-template-engine.md) and [L06, extraction, functions and skills](../../../design/low-level-design/L06-extraction-functions-and-skills.md)
