# Templates and skills

**Level:** Intermediate → Advanced · **Status:** Built (phase C4, with ontologies and profiles in C5.10); component tests that need PostgreSQL wait for Docker (C6 record)

## In short

How Prism-RAG treats a kind of content is not code and not a screen: it is a **template**, a short declarative document in YAML or JSON. An ingestion template says how a document is parsed, chunked, enriched, extracted from and indexed. An extraction template says what a model pulls out of it and into what shape. A compilation template says what is built over a whole dataset. A retrieval template says how a question is answered. Templates are versioned, inherit from one another, are validated before they are published, and can be tried on a sample before any dataset uses them.

A template that asks a model to do something names a **skill**: a folder with a `SKILL.md` of instructions and the files they refer to. The template carries the shape of the result and the **supporting functions** that clean it (normalise a date, resolve an entity, validate against a schema). So a template author writes the *what*, a skill author the *how*, and neither writes code.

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
| Ontology | `entityTypes` (name, description, aliases, examples, typed attributes with a `normalise` function), `relationTypes` (name, `from`, `to`, `symmetric`), `rules` for unknown types | `builtin/legal` names courts, statutes, parties and what joins them |
| Profile | `architecture`, `summary`, `requires`, `parameters` (a JSON Schema of what a user may set), the templates of the architecture, and `bindings` from each parameter to the places it is written | `builtin/graph` names `builtin/graph` compilation and retrieval with an ontology parameter |

A request that names a retrieval template may only narrow it: a lower `topN`, a higher threshold, a subset of datasets. Anything wider is refused with `retrieval.template_widened`.

**Applying a profile.** `POST /rag/v1/datasets/{id}:apply-profile` with `{ "profile": "builtin/graph", "parameters": { … }, "dryRun": true }` says which templates it would create, which pins it would set and how many documents would be ingested again; without `dryRun` it does it. Each template whose values differ from the profile's becomes a tenant template that extends it. `GET /rag/v1/catalog/profiles` lists the built-in profiles with their parameters and whether this deployment can serve each one.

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

The answer lists the pins, each with its version, identity and `match`, and `affectedDocuments`: how many documents' configuration changes. Every template must be an ingestion template, the last one must have no `match` (it takes whatever the others do not), and each must embed with the dataset's embedding model. A new pin applies to documents ingested afterwards; `POST /rag/v1/datasets/{id}/documents:reapply` ingests again the documents whose configuration changed (`dryRun` only counts them), and `prism-rag dataset templates set` and `prism-rag dataset templates reapply` do the same from the command line. Stages whose inputs did not change are found and skipped, so a re-run costs only what changed.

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
