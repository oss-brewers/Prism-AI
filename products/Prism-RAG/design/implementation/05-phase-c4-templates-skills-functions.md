# Phase C4 — Templates, Skills and Functions

**Goal:** ingestion, extraction, compilation and retrieval are configured by versioned templates that name skills and supporting functions. This is the first phase that adds capability. It is written test first, in the Templates module that C1.7 created, against [L04](../low-level-design/L04-template-engine.md) and [L06](../low-level-design/L06-extraction-functions-and-skills.md).

**Work packages:** 10 · **Engineer-weeks:** 14 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| C4.1 | The template document, canonical form and identity | M | C1.7 |
| C4.2 | The store, the life cycle and the routes | M | C4.1, C3.4 |
| C4.3 | Validation and the catalogue | L | C4.2 |
| C4.4 | Ingestion templates, with parity | L | C4.3, C3.2 |
| C4.5 | Supporting functions | L | C4.1 |
| C4.6 | The skill library | M | C4.2 |
| C4.7 | The extract stage | L | C4.4, C4.5, C4.6 |
| C4.8 | Compilation templates; compilers and memory on extraction | M | C4.7 |
| C4.9 | Trying, exporting and the command line | M | C4.7 |
| C4.10 | Domain ontologies | M | C4.8 |

**Exit:** milestone *Templated*. A template and a skill for a fixture document type are written as files, validated, tried on a sample, published and pinned through the command line, and the dataset then ingests with them.

C4.5 depends only on C4.1 and can be done beside C4.2 to C4.4 by a second engineer.

---

### C4.1 — The template document, canonical form and identity

**Requirements:** RAG-TPL-1, RAG-TPL-2, RAG-TPL-3 · **From:** K4.1 · **Depends on:** C1.7 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Ingestion/PrismRag.Ingestion/Domain/EffectiveConfiguration.cs`, whose `Canonical` and `HashJson` are the seed of the canonical form; `PrismRag.Abstractions/Common/JsonSchemaChecker.cs` |
| Code | In `PrismRag.Templates.Contracts`: `TemplateKind`, `TemplateDocument`, the typed bodies of the four kinds (L04, section 1), `ResolvedTemplate`, `TemplateReference` with its parser for `name`, `name@n`, `name@sha256:…`, `builtin/name@n`. In `PrismRag.Templates/Engine`: `TemplateCanonical` (RFC 8785 bytes; identity as SHA-256, with `name`, `description` and `labels` left out); `TemplateMerge` (inheritance, L04, section 3); `TemplateDefaults` with its `Version`; the four JSON Schemas as embedded resources; a YAML reader that converts to the JSON model. `EffectiveConfiguration` keeps its own canonical writer, whose hashes differ from `TemplateCanonical`'s, until C4.4 builds the configuration from templates; a test pins today's configuration hashes |
| Tests | `TemplateCanonicalTests`: member order, numbers and escaping by the RFC's vectors; null equals absent; lists keep order; the identity ignores name and labels and changes with any behaviour-bearing value, by a property-based test · `TemplateMergeTests`: object merge, list replacement, removal by null · `TemplateReferenceTests` · `TemplateYamlTests`: a YAML template and its JSON form have one identity · `ConfigHashStabilityTests` |
| Verify | `test-unit -Project PrismRag.Templates.Tests`; `mutation -Project PrismRag.Templates` |
| Done when | A template of any kind can be read from JSON or YAML, merged with a parent, and given a stable identity |

### C4.2 — The store, the life cycle and the routes

**Requirements:** RAG-TPL-2, RAG-ACC-3 · **From:** K4.1 · **Depends on:** C4.1, C3.4 · **Size:** M

| | |
|---|---|
| Starts from | The Templates module's context (C1.7); the grants of the Access module |
| Code | Tables `templates` and `template_versions` (L02, section 4), with the immutability trigger and row-level security on `tenant_id`. Built-in templates are read from the module's resources, not stored as rows, until C6.1 makes the tenant a string. `ITemplateService`: `SaveDraftAsync` (compare-and-set on the draft's hash), `PublishAsync` (resolve, identity, unchanged-if-equal, the template's row locked, the outbox event `templates.published`, the audit record), `RetireAsync`, restore, set-current, `ResolveAsync` with a process cache by version identifier, and usage lookup. Routes of L10, section 2, in a route group `Templates`. Grants on a template (reader, editor, owner) come with C6.2's permissions; until then the tenant's role decides. Publication at this point checks form and inheritance; C4.3 adds the rest |
| Tests | `TemplateStoreTests`: a draft save with a stale hash is refused with the current draft; publishing an unchanged draft returns the same version; a version row cannot be updated (the trigger); two tenants never see each other's templates; every tenant reads built-in ones · `TemplateLifecycleTests`: retire, restore, set-current; a retired version resolves for an existing pin and is refused for a new one · `TemplateRoutesTests`: JSON and YAML bodies; problem codes |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | A template can be drafted, published, retired and resolved through the API, with its versions immutable |

### C4.3 — Validation and the catalogue

**Requirements:** RAG-TPL-4, RAG-TPL-10 · **From:** K4.1, K4.7 · **Depends on:** C4.2 · **Size:** L

| | |
|---|---|
| Starts from | The descriptors of the processing ports in `PrismRag.Abstractions/Documents/DocumentProcessing.cs`: `ParserDescriptor`, `ChunkerDescriptor`, `EnricherDescriptor`, `CompilerDescriptor` (which has an `OptionsSchema`); `Modules/Knowledge/.../Application/ParserCatalog.cs` and the route `catalog/parsers`; the chunkers' options classes in `Plugins/Processing/PrismRag.Plugins.Chunking` |
| Code | `OptionsSchema` on the parser, chunker and enricher descriptors, filled for every shipped plugin from its options class by a schema generator, and checked in each plugin's tests. `TemplateValidator` with the seven passes and the codes `TPL-101` to `TPL-702` (L04, section 5), each rule of passes 3 to 7 a class with its code and pass (passes 1 and 2, the form and the resolution, run first as the validator's own steps); pointer mapping back through a merge. Passes that need what later packages add (functions in C4.5, skills in C4.6, strategies in C5.1) are written against the catalogue interfaces `IFunctionCatalogue`, `ISkillLibrary` and `StrategyRegistry`, with empty implementations for now. Model targets are checked through `IModelResolver.DescribeAsync`. The catalogue routes `catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers`, `/templates` (the kinds' schemas and the built-in templates), `/capabilities`, each with an entity tag that changes with the loaded plugins. The parsing modes' list moves from `catalog/templates` to `catalog/parsing-modes` until C4.4 removes it. Publication now validates at the publish stage |
| Tests | `TemplateValidatorTests`: one test for each code, with a template that has exactly that fault, asserting the code, the severity and the pointer; a template with an inherited fault points at `/extends` · `DescriptorSchemaTests`: every shipped plugin's options class round-trips through its schema · `CatalogueRoutesTests`: the lists equal the loaded plugins; the tag changes when the set does · golden files: a set of valid and invalid templates with their expected findings |
| Verify | `test-unit`, `test-component`, `test-conformance`, `openapi-check` |
| Done when | No invalid template can be published, and each finding says where and how to fix it. A client can list every plugin with the schema of its options |

### C4.4 — Ingestion templates, with parity

**Requirements:** RAG-TPL-5 to RAG-TPL-8, RAG-KNW-1, RAG-ING-10, RAG-ORG-3 · **From:** K4.2 · **Depends on:** C4.3, C3.2 · **Size:** L

| | |
|---|---|
| Starts from | `ParsingModeConfiguration`, the adapter of C1.4; `datasets.parsing_mode`; `Modules/Knowledge/PrismRag.Knowledge.Contracts/KnowledgeContracts.cs` (`ParsingMode`, `ParserSettings`, `ChunkerSettings`, `IndexerSettings`, `EnrichmentSettings`); the thirteen pipeline documents kept as fixtures by C3.2; `Plugins/Processing/PrismRag.Plugins.Chunking/TemplateSupport.cs` |
| Code | Thirteen built-in ingestion templates as YAML under `PrismRag.Templates/Builtin/templates/ingestion/`, written from the pipelines and from `BuiltInPipelineResolver`'s defaults: `general`, `one`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`, `enriched`. Built-in templates are read from the module (C4.2's deviation), and the parsing modes' defaults written as templates give the stage runner the same settings, through `IngestionTemplateMapping`. `dataset_templates` (L02, section 3) and `documents.template_version_id`. `EffectiveConfiguration.Resolve`: the pins, `match` (media types, path glob, metadata conditions), the document's overrides, the models, the budgets (L05, section 1). `PUT /datasets/{id}/templates`, with the checks of L04, section 6, and the count of affected documents; `POST /datasets/{id}/documents:reapply` with `dryRun`. A dataset without pins ingests with its parsing mode; `parsing_mode` and `ParsingMode` leave with the dataset routes' new shape in C6.6, which converts each dataset's mode to pins. Budgets from the template reach the parser and the runner (L05, section 7) |
| Tests | `Parity.Tests`, class (a), now `BuiltInTemplateParityTests`: for each of the thirteen, the chunks from the built-in template equal the recording · `TemplateMatchTests`: media types with wildcards; path globs; metadata conditions; first match wins; the last pin must have no `match` · `EffectiveConfigurationTests`: overrides; model fallbacks; budgets only lower · `ParsingModeMigrationTests`: for each shape of `parsing_mode` in the fixtures, the dataset's effective configuration hash after the migration equals its hash before, so that no document is re-ingested by the change · `ReapplyTests`: the dry run counts exactly the documents whose hash differs · `BuiltInTemplateTests`: each validates without a finding, and the identities equal a committed list |
| Verify | `test-unit`, `test-component`, `test-integration`, `test-parity`, `test-eval` |
| Done when | Every dataset ingests through pinned templates with the chunks its pipeline gave. No type or column named after a parsing mode or a pipeline remains |

### C4.5 — Supporting functions

**Requirements:** RAG-FUN-1 to RAG-FUN-4 · **From:** K4.3 · **Depends on:** C4.1 · **Size:** L

| | |
|---|---|
| Starts from | `Plugins/Processing/PrismRag.Plugins.Compilation/DateNormalizer.cs`, `EntityResolver.cs`, `ThresholdClusterer.cs`; `Plugins/Processing/PrismRag.Plugins.Chunking/DelimiterSplitter.cs`, `HeadingDetection.cs`, `StructuredChunkers.cs` (column type inference); `Modules/Retrieval/PrismRag.Retrieval/Analysis/QueryNormalizer.cs`, `Ranking/TagInference.cs`; `PrismRag.Abstractions/Common/JsonSchemaChecker.cs`; `Infrastructure/Security/PatternRedaction.cs`; `Chunk.ComputeId` |
| Code | In `PrismRag.Abstractions/Functions`: `IKnowledgeFunction`, `FunctionDescriptor`, `FunctionContext`, `IReferenceData`, `IFunctionCatalogue` (L01, section 3.2). `PortId.KnowledgeFunction` and `IPluginBuilder.AddKnowledgeFunction<T>()`. A new plugin, `Plugins/Processing/PrismRag.Plugins.Functions` (`functions.builtin`), with the twelve functions of L06, section 4.3, each a thin class over the existing code, which is made public or moved into a shared internal library where the function and its original caller both need it; the original callers then call the function's implementation, so that there is one. `FunctionInvoker`, with both schema checks and the time limit. `ReferenceData` over `IDatasetRowQueries`, with `GenerationKey`. `apply` on the `chunk` stage (L05, section 4.2). The route `catalog/functions`. The kit `TCK-FUNCTION` in `PrismRag.Conformance`, with an instrumented context that fails on network, file, clock, random or model access |
| Tests | `TCK-FUNCTION` on each of the twelve · for each function, the tests of the code it was lifted from, moved or shared · `FunctionInvokerTests`: an input or output outside the schema fails; a timeout fails · `ReferenceDataTests`: the generation key changes with the dataset's content · `ChunkApplyTests`: a function that changes a chunk's text changes its identifier, and the stage key includes the function's reference |
| Verify | `test-unit`, `test-conformance`, `test-parity` (the chunkers and compilers still give their recorded output) |
| Done when | A template can name a function by `id@version`; the built-in pack passes its kit; the code each was lifted from calls it |

### C4.6 — The skill library

**Requirements:** RAG-SKL-1 to RAG-SKL-6, RAG-CHK-4, RAG-HST-5 · **From:** K4.4 · **Depends on:** C4.2 · **Size:** M

| | |
|---|---|
| Starts from | The skill space aggregate and index in the Templates module (C1.7); the tables `skill_spaces`, `skills`; the stored prompts: `Plugins/Processing/PrismRag.Plugins.Enrichment/EnrichmentPrompts.cs`, `Plugins/Processing/PrismRag.Plugins.Compilation/CompilationPrompts.cs` and the prompts in each compiler, `Modules/Memory/.../Application/Extraction.cs` |
| Code | `skills`, `skill_versions`, `skill_files` (L02, section 4), by a migration that turns each indexed skill of a skill space into a skill with one version, and drops `skill_spaces`. `ISkillLibrary`: `PutVersionAsync` (path rules, the scanner, the upload limits, the version as a hash over paths and content hashes), `SearchAsync` over the generated full-text column, `FindAsync`, `OpenFileAsync`, `BuildPromptAsync` with the token budget (L06, section 5). Routes of L10, section 3, in a route group `Skills`. Built-in skills as folders under `PrismRag.Templates/Builtin/skills/`, their `SKILL.md` bodies taken from the stored prompts, with the placeholders kept: `builtin/keywords`, `questions`, `summary`, `metadata-fields`, `entities-and-relations`, `claims`, `timeline-events`, `memory-items`, `community-report`. `EnrichmentContext` gains `Instructions`; the `enrich` stage fills it from the stage entry's skill or the enricher's built-in one, and the enrichers stop reading their own prompt constants. A dataset's per-prompt overrides (`EnrichmentSettings.Prompts`) are converted by the migration of C4.4 into a tenant skill for each. `ISkillScriptRunner` and `SkillScriptRequest` in the hosting abstractions, with no implementation shipped; a script step (`{ script: scripts/… }`) under `apply` and `map`, run through the runner with the skill's files read-only (L06, section 5.4); validation rule `TPL-405` refuses a template that uses a script where the host supplies no runner; the start-up report and `catalog/capabilities` say whether one is supplied |
| Tests | `SkillVersionTests`: the same folder gives the same version; a changed file gives another; a path with `..` or a leading slash is refused; a folder without `SKILL.md` is refused · `SkillPromptTests`: instructions first; only resources the instructions name, in order of mention; a resource that does not fit is named as left out; binary files are never included; the prompt is the same for the same version and budget · `SkillAccessTests`: a tenant reads its own and the built-in ones · `EnricherPromptParityTests`: each enricher, given its built-in skill, sends the prompt it sent from its constant, byte for byte · `SkillScriptTests`: with a scripted runner, a script step receives its input and the skill's files and its output continues the stage; without a runner, publication is refused with `TPL-405` |
| Verify | `test-unit`, `test-component`, `test-security`, `test-parity` |
| Done when | A template can name a skill at a version, a caller can search and read skills, and the enrichers' prompts come from skills with no change in what a model is sent |

### C4.7 — The extract stage

**Requirements:** RAG-XTR-1 to RAG-XTR-8, RAG-SEC-3 · **From:** K4.5 · **Depends on:** C4.4, C4.5, C4.6 · **Size:** L

| | |
|---|---|
| Starts from | The stage runner (C1.4); `Plugins/Processing/PrismRag.Plugins.Enrichment/DocumentEnrichers.cs` (the metadata enricher: its sampling of chunks, its schema from field definitions, its typing and repair); `enrichment_cache` |
| Code | `ExtractStage : IIngestionStage`, between `enrich` and `compile`, with its key (L05, section 2). `ExtractionRunner` (L06, section 1): units by scope; `IChunkSelector` with `all`, `spread`, `first`, `outline`, `search`; prompt assembly in the fixed order, with source blocks and escaped closing tags; the call through `IModelResolver` with structured output and `FunctionInvokingChatClient` bounded by `limits.rounds` over `FunctionTools`; `Map`, `Validate`, `onInvalid` with one repair; the cache in `enrichment_cache` under the `x:` key. `IExtractionTarget` and the targets `metadata`, `record` (kinds `x_<kind>`), `claims` (the quote must be found in its chunk), and `artifact:<kind>`; `graph` and `memory` are added in C4.8. `IExtractionService`, the contract other modules call. The built-in template `builtin/metadata-fields@1`, whose schema is built from the dataset's metadata field definitions, replaces the metadata enricher, which is deleted. Counters and the run's token budget |
| Tests | `ExtractionRunnerTests`: each `select`; the prompt's order; a function the template does not list is refused when a model names it; rounds beyond the bound end with a final answer; a function's failure is an error result; `repair-once`, `drop` and `fail`; a required template's drop fails the stage · `ExtractionTargetTests`: each target's write; a claim whose quote is not in its chunk is dropped · `ExtractionCacheTests`: unchanged content and template make no model call; a changed reference table re-runs only extractions that looked something up in it · `Parity.Tests`, class (b), now `MetadataExtractionParityTests`: `builtin/metadata-fields` gives the recorded fields · `InjectionCorpusTests` (extraction): documents that carry instructions change no extracted value |
| Verify | `test-unit`, `test-component`, `test-integration`, `test-security`, `test-parity` |
| Done when | A tenant extracts a schema of its own from its documents with a template and a skill and no code, and the metadata parity holds |

### C4.8 — Compilation templates; compilers and memory on extraction

**Requirements:** RAG-CMP-1, RAG-CMP-2, RAG-GRF-1, RAG-MEM-2, RAG-TPL-1 · **From:** K4.6 · **Depends on:** C4.7 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Compilation/.../Application/TemplateGroups.cs`, `Domain/Compilation.cs` (`TemplateGroup`), the tables `compilation_template_groups`, `compilation_templates`; the compilers in `Plugins/Processing/PrismRag.Plugins.Compilation` (`GraphCompiler.cs`, `TreeCompiler.cs`, `TimelineCompiler.cs`, `MindMapCompiler.cs`, `WikiCompiler.cs`); `Modules/Ingestion/.../Pipeline/Compiling.cs`, now the `compile` stage; `Modules/Memory/.../Application/Extraction.cs` (470 lines) |
| Code | Compilation templates: the built-ins `builtin/standard@1`, `builtin/graph@1` and `builtin/wiki@1`, written from the built-in template groups and named by the built-in profiles. `CompilationContext` gains `Extraction` (`ICompilerExtraction`), filled from `IExtractionService` where the host has one. The graph compiler's map step runs `builtin/entities-and-relations@1`; the tree compiler's claims `builtin/claims@1`; the timeline compiler `builtin/timeline-events@1` with `dates.normalise`; a prompt of the dataset's own wins over the template, and a host without extraction keeps the compilers' prompts. The mind map keeps its prompt. The compilers keep writing their prose (summaries, wiki pages) through a chat client, with instructions from a skill. The Memory module's extraction runs `builtin/memory-items@1` through `IExtractionService`, with the scope `message` and the memory's chat model (`ExtractionRequest.Model`), for each type the memory has no prompt of its own for. The migration of template groups to compilation templates, `template_version_id` on `compile_backlog` and `compile_runs`, the removal of the group tables and routes, `CompilationContext.Models`, and `memories.extraction` becoming `extraction_template_version_id` are C7.1's, which writes the schema as one baseline |
| Tests | The existing `PrismRag.Compilation.Tests`, `PrismRag.Plugins.Compilation.Tests` and `PrismRag.Memory.Tests`, with the scripted model answers of their fixtures: what each compiler and the memory extraction produce is unchanged · `ExtractionTemplateTests`: the graph and the timeline from their templates equal those from the prompts; a dataset's prompt wins; a failed extraction is a warning; a claim stands only where its quote is in its chunk · `MemoryTemplateTests` · `TCK-COMPILER` on each compiler (`CompilationTemplateMigrationTests` with C7.1) |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-integration` |
| Done when | Every model-driven extraction of facts in the product runs an extraction template where the host has the extraction service (no template group remains after C7.1) |

### C4.9 — Trying, exporting and the command line

**Requirements:** RAG-TPL-5, RAG-TPL-9, RAG-API-6 · **From:** K4.7 · **Depends on:** C4.7 · **Size:** M

| | |
|---|---|
| Starts from | The platform's pipeline test, deleted in C3.2, for its behaviour (a sample, a sink in place of the indexer, results read back and removed); `Hosts/PrismRag.Cli/PipelineCommands.cs`, `DatasetCommands.cs` |
| Code | `POST /templates:test` (L04, section 8), dispatched by kind to an `ITemplateTrialRunner`: for ingestion, the stage runner with the Indexer as a sink under a document identifier no dataset has, its results read back and its blobs removed before it answers; for extraction, the runner on the sample's passages; compilation and retrieval tests and document or blob samples come with C5.1. The answer of L10, section 2, with `include` and lists cut to 50 entries; prompts only for the template's editors; 20 tests a minute per tenant; model use under the run `template-test:…`. `POST /templates:export` and `:import`, with the tenant templates and skills the templates name, as one archive whose sources pin what they name by identity; import reports what was created, what existed by identity and what could not be resolved. The command line: `prism-rag template list`, `validate`, `test`, `publish`, `retire`, `export`, `import`, `diff`; `prism-rag skill list`, `push`, `show`, `pull`; `prism-rag dataset templates show`, `set`, `dataset reapply`. `PipelineCommands.cs` deleted (done in C3). The kit `TCK-TEMPLATE`, applied to the built-in ingestion templates with recorded results |
| Tests | `TemplateTestRunTests`: an extraction test gives its items and its editor its prompts; an ingestion test runs its stages, makes no dataset and leaves no blob; `stopAfter`; an unknown result, a document sample and too many tests are refused · `TemplateExportImportTests`: a round trip keeps every identity, a second import finds them existing; an import into a tenant without a named function's plugin reports it · `BuiltInTemplateKitTests` (`TCK-TEMPLATE`) · `CliTemplateTests`: the commands against a test host, and the end-to-end test of the milestone: files in a folder → `skill push` → `template validate` → `template test` → `template publish` → `dataset templates set` → an upload ingested with the extraction (its retrieval by metadata filter with C5.1) |
| Verify | `test-unit`, `test-component`, `test-integration`, `openapi-check` |
| Done when | Milestone *Templated* holds |

### C4.10 — Domain ontologies

**Requirements:** RAG-ONT-1 to RAG-ONT-6 · **From:** new (the owner's request of 2026-12-26) · **Depends on:** C4.8 · **Size:** M

| | |
|---|---|
| Starts from | The template kinds of C4.1; the graph target of C4.8; `Plugins/Processing/PrismRag.Plugins.Compilation/GraphCompiler.cs`, `EntityResolver.cs` |
| Code | The kind `ontology` (L04, section 1.5): its body, its JSON Schema, the rules `TPL-641` to `TPL-643`. `OntologyModel` in `PrismRag.Templates.Contracts`: types, aliases, attributes, relation constraints, and `ClassifyEntity`/`ClassifyRelation`. The extraction runner with an ontology (the template's, or `ExtractionRequest.Ontology`): the type block in the prompt, the schema's `type` narrowed to an enumeration, the result classified before it is validated (`OntologyClassification`: mapping by name and alias, `rules`, relations kept between the types they allow, attributes normalised by their functions), `ExtractionOutcome.OntologyMapped` and `OntologyDropped`. The graph compiler takes the `ontology` option and hands it to the extraction (`ICompilerExtraction`), keeping the classified types. Built-in ontologies `builtin/general@1`, `organisation@1`, `legal@1`, `biomedical@1` as YAML. `GET /catalog/ontologies` |
| Tests | `OntologyValidationTests`: each code · `OntologyMappingTests`: a type by name, by alias, unknown under each rule · `GraphOntologyTests`: a relation whose ends the ontology does not allow is dropped; an attribute is normalised · `OntologyIdentityTests`: a changed ontology changes the compilation configuration's hash, an unchanged one does not |
| Verify | `test-unit`, `test-component` |
| Done when | A tenant writes an ontology for its domain, names it in an extraction, and the graph holds only its types |
