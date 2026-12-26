# Migration mapping — version 1

This document describes the source formats the migration toolkit (`prismrag-migrate`, WP-10.5) reads, and how each
element of the source becomes a Prism-RAG resource. It is maintained with the tool and is the only place that
describes the formats of the reference implementation; the product specification, the design and the user
documentation link here rather than repeat it. The source is called *the source platform* below.

## 1. Versions

| Mapping version | Source schema generation | Reader |
|---|---|---|
| 1 | The source platform's relational schema as analysed on 2026-11-23, in which the default models of a team are kept on the owner's membership row; the earlier generation that kept them on the team row is read too | `ExportReader.MappingVersion = 1` |

An export names the mapping version it was made for in its manifest (section 2), and the tool refuses any other.
A change that reads a column differently, or maps a value to something else, raises the version: a new version is
added to the table above, the reader keeps reading the versions it still supports, and the change is recorded in the
work package's deviations log. Adding a value to a table of section 4, 5 or 7 that the mapping did not know before
does not change the version.

## 2. The export

An export is a folder:

```text
<export>/
├─ manifest.json          what the export is (below)
├─ tables/<table>.tsv     one file per table of section 3, as the database client writes it in batch mode
└─ objects/<bucket>/<object name>
                          the source's object storage, one folder per bucket, each object under its own name
```

`manifest.json`:

```json
{ "format": "prism.rag.migration.export", "mappingVersion": 1, "sourceSchema": "free text", "exportedAt": "free text" }
```

### Making an export

The source platform keeps its relational data in a MySQL-compatible database and its files in an S3-compatible object
store. An operator makes the export with those systems' own clients, while the source platform is stopped or read-only:

1. For each table of section 3, write the result of a `SELECT` of the columns the table lists to
   `tables/<table>.tsv` with the database client's batch mode, which writes a header line and tab-separated rows
   with backslash escapes:

   ```sh
   mysql --batch --default-character-set=utf8mb4 -h <host> -u <user> -p <database> \
     -e "SELECT id, email, nickname, language, is_active, is_superuser, status FROM user" > tables/user.tsv
   ```

   Name the columns rather than selecting all of them, and leave out the secret columns of section 3.3: the tool does
   not read them, but an export without them is safer to move. Do not use `--raw`: the escapes are what keep a value
   with a tab or a line break on its line.
2. Copy every bucket of the object store into `objects/`, keeping the object names, for example
   `mc mirror <alias> objects/` or `aws s3 sync s3://<bucket> objects/<bucket>` for each bucket.
3. Write `manifest.json`.

### The table format

The first line names the columns. Each further line is a row; values are separated by a tab. Within a value a
backslash escapes a tab (`\t`), a line break (`\n`), a carriage return (`\r`), a NUL (`\0`) and itself (`\\`). The
unescaped word `NULL`, or `\N`, is a value that is not there. Columns are found by name, in any order and whatever
their case; columns the tool does not use are ignored. A JSON column is read from its text.

## 3. Tables and columns

A row whose `status` is `0` is a row the source platform deleted and kept: it is left out, and the report counts it.

### 3.1 Tables the export must have

| Table | Required columns | Optional columns | Becomes |
|---|---|---|---|
| `user` | `id`, `email` | `nickname`, `language`, `is_active`, `is_superuser`, `status` | A user |
| `tenant` | `id` | `name`, `status`; the default-model columns of section 3.4 in the earlier schema | A workspace |
| `user_tenant` | `user_id`, `tenant_id`, `role` | `id`, `status`, the default-model columns of section 3.4 | An invitation to the workspace |
| `knowledgebase` | `id`, `tenant_id`, `name` | `description`, `language`, `permission`, `embd_id`, `parser_id`, `parser_config` (JSON), `similarity_threshold`, `vector_similarity_weight`, `pagerank`, `created_by`, `status` | A dataset |
| `document` | `id`, `kb_id`, `name` | `location`, `size`, `parser_id`, `status` | A document, from its original file |

### 3.2 Tables the export may have

| Table | Required columns | Optional columns | Becomes |
|---|---|---|---|
| `tenant_llm` | `tenant_id`, `llm_factory`, `llm_name` | `id`, `model_type`, `api_base`, `max_tokens`, `status` | Provider instances and their models |
| `file` | `id`, `parent_id` | `location`, `source_type` | Where a document's file is stored (section 3.5) |
| `file2document` | `file_id`, `document_id` | — | The same |
| `dialog` | `id`, `tenant_id`, `name` | `description`, `language`, `llm_id`, `llm_setting` (JSON), `prompt_config` (JSON), `similarity_threshold`, `vector_similarity_weight`, `top_n`, `top_k`, `rerank_id`, `kb_ids` (JSON array), `meta_data_filter`, `status` | A chat assistant |
| `user_canvas` | `id`, `user_id`, `dsl` (JSON) | `tenant_id`, `title`, `description`, `permission`, `canvas_category`, `tags` (comma-separated), `status` | An agent (section 7) |

A missing optional table is noted in the report and nothing of it is imported.

### 3.3 Secrets

These columns hold secrets. The tool never reads their values into memory; it counts the values it skipped so that the
report can say the export should leave them out.

| Table | Columns |
|---|---|
| `user` | `password` (a hash in the source's own format, which Prism-RAG cannot verify), `access_token` |
| `tenant_llm` | `api_key` |
| `tenant` | `public_key` |

In a graph (`user_canvas.dsl`), a tool's setting named `api_key`, `apikey`, `password`, `smtp_password`, `secret`,
`access_token`, `token`, `app_secret` or `client_secret` is replaced by a mark as the graph is read; the converter
reports that the tool needs a credential in Prism-RAG.

Passwords are not migrated: each imported user sets one through the password reset, or signs in with the deployment's
single sign-on. API keys of model providers are not migrated either; the operator gives them in the import options
(section 8) or enters them in Prism-RAG afterwards.

### 3.4 Default models

The columns `llm_id` (chat), `embd_id` (embedding), `rerank_id` (rerank), `img2txt_id` (vision), `asr_id`
(speech-to-text) and `tts_id` (text-to-speech) name a team's default models as `model@provider`. They are read from the
owner's `user_tenant` row, and from the `tenant` row when the owner's row has none.

### 3.5 Where a document's file is

When a `file2document` row links the document to a `file` whose `source_type` is empty or `local`, the file is
`objects/<file.parent_id>/<file.location>`. Otherwise it is `objects/<document.kb_id>/<document.location>`, or
`<document.name>` when the location is empty. A path with an empty, `.` or `..` segment, or one that leaves the
`objects` folder, is refused and the document is reported and not imported.

## 4. Value tables

### 4.1 Users, teams and roles

| Source | Prism-RAG |
|---|---|
| A user | A user made by the platform administrator who runs the import, with a random password nobody knows. `is_superuser = 1` makes a platform administrator; `is_active = 0` a deactivated account. A user whose email address is already in Prism-RAG is matched, not made again |
| A team (`tenant`) | A team workspace of the same name, owned by the account that runs the import (the API makes a workspace for the caller only) |
| A membership (`user_tenant`) | An invitation to the workspace: role `owner` → `admin` (and the report asks the operator to transfer the workspace to that user once they accept), `admin` → `admin`, `normal` → `editor`, `invite` → `editor`; any other role → `editor`, reported |

### 4.2 Languages

`English` → `en`, `Chinese` → `zh`, `Traditional Chinese` → `zh-Hant`, `Japanese` → `ja`, `Korean` → `ko`, `German` → `de`,
`French` → `fr`, `Spanish` → `es`, `Italian` → `it`, `Portuguese` → `pt`, `Portuguese BR` → `pt-BR`, `Russian` → `ru`,
`Arabic` → `ar`, `Vietnamese` → `vi`, `Indonesian` → `id`, `Turkish` → `tr`, `Dutch` → `nl`, `Polish` → `pl`,
`Ukrainian` → `uk`. Any other language is reported and the dataset is English.

### 4.3 Model providers and model types

| Source provider (`llm_factory`) | Prism-RAG provider |
|---|---|
| `OpenAI` | `openai` |
| `Azure-OpenAI` | `azure-openai` |
| `Anthropic` | `anthropic` |
| `Gemini`, `Google Cloud` | `google` |
| `Bedrock` | `bedrock` |
| `Ollama` | `ollama` |
| `OpenAI-API-Compatible`, `VLLM`, `LocalAI`, `LM-Studio`, `Xinference`, `GPUStack`, `DeepSeek`, `Mistral`, `Groq`, `OpenRouter`, `TogetherAI` | `openai-compatible` |

Any other provider is reported as unmapped, with its models, unless the import options name a Prism-RAG provider for
it. The models of one provider and address in a team become one provider instance in the workspace, named after the
source provider in lower case (`openai`, then `openai-2` for a second address). A model the provider lists is used as
it is; any other is added by hand, with its context window from `max_tokens`.

| Source model type | Capabilities |
|---|---|
| `chat` | `chat` |
| `embedding` | `embedding` |
| `rerank` | `rerank` |
| `image2text` | `chat`, `vision` |
| `speech2text` | `speech-to-text` |
| `tts` | `text-to-speech` |

A source model reference `model@provider` becomes `model@<instance>@<provider id>`.

## 5. Datasets: the settings mapping table

The source's template (`parser_id`) becomes a Prism-RAG template: `naive` and `general` → `general`; `qa`, `manual`,
`table`, `paper`, `book`, `laws`, `presentation`, `picture`, `one`, `audio` and `email` keep their name. Any other
template is reported and the dataset uses `general`.

The settings (`parser_config`):

| Source setting | Templates it applies to | Prism-RAG setting |
|---|---|---|
| `chunk_token_num` | `general`, `manual`, `paper`, `book`, `laws`, `audio`, `email` | `chunker.chunkSize`, brought within 64 to 8,192 with a warning |
| `delimiter` | the same | `chunker.delimiters`: each character on its own, text between backticks as one delimiter |
| `overlapped_percent` | the same | `chunker.overlapPercent`; a fraction is read as a share; at most 50, with a warning |
| `children_delimiter` with `enable_children` | the same | `chunker.childDelimiters` (at most 100 characters) |
| `auto_keywords` | every template | `enrichment.keywords`, 0 to 30 |
| `auto_questions` | every template | `enrichment.questions`, 0 to 10 |
| `filename_embd_weight` | every template | `indexer.filenameWeight`, 0 to 1 |
| `pages` (`[[from, to], …]`) | every template | `parser.pageRanges` (`from-to,…`); every page when a range covers 1 to 100,000 |
| `layout_recognize` = `false` or `Plain Text` | every template | `parser.ocr = false` |

Under a template the first column does not name, those settings are not used and are left out without a finding.

Settings known to have no equivalent, reported as unmapped only when they do something (a feature switched on, a list
that is not empty, a number that is not zero): `raptor` and `graphrag` (summary trees and graphs come from a
compilation template group in Prism-RAG), `tag_kb_ids` and `topn_tags` (tag sets are set up again), `toc_extraction`,
`table_context_size`, `image_context_size`, `entity_types`; and, never reported, `layout_recognize` with any other value
(Prism-RAG chooses the parser for each format), `html4excel` and `task_page_size`. **Any other setting is reported as
unmapped with its value.**

The other columns: `name`, `description` as they are; `language` by section 4.2; `pagerank` → `priority` (0 to 100);
`embd_id` → the dataset's embedding model when that model is imported, otherwise the workspace's default, reported;
`permission` → the dataset is shared with the workspace in every case, because the account that runs the import owns
it, and a dataset only its creator saw is reported with a warning; `similarity_threshold` and
`vector_similarity_weight` are noted, as Prism-RAG keeps them on the assistants and agents that search.

A document whose template differs from its dataset's is ingested with the dataset's, with a warning.

## 6. Chat assistants (`dialog`)

| Source | Prism-RAG assistant |
|---|---|
| `name`, `description` | `name`, `description` |
| `llm_id` | `chatModel`, when the model is imported; otherwise the workspace's default, reported |
| `llm_setting`: `temperature`, `top_p`, `presence_penalty`, `frequency_penalty` (each unless its `…Enabled` flag is false) | `temperature`, `topP`, `presencePenalty`, `frequencyPenalty`, with `preset = manual` when any is set |
| `llm_setting.max_tokens` (unless `maxTokensEnabled` is false) | `maxOutputTokens` |
| `prompt_config.system` | `systemPrompt` (both write the passages as `{knowledge}` and variables as `{key}`) |
| `prompt_config.prologue` | `greeting` |
| `prompt_config.empty_response` | `emptyResponse` |
| `prompt_config.parameters` | `variables`, without `knowledge` |
| `prompt_config.quote` | `features.citations` |
| `prompt_config.refine_multiturn` | `features.multiTurn`, `retrieval.multiTurn` |
| `prompt_config.keyword` | `features.keywordAnalysis`, `retrieval.keywordAnalysis` |
| `prompt_config.tts` | `features.textToSpeech` |
| `prompt_config.cross_languages` | `retrieval.crossLanguages`, by section 4.2 |
| `prompt_config.use_kg` | `retrieval.expandGraph`, with a warning |
| `similarity_threshold` | `retrieval.similarityThreshold` |
| `vector_similarity_weight` | `retrieval.keywordWeight` = 1 − the vector weight |
| `top_k` | `retrieval.rerankCandidates` (1 to 1,024) |
| `top_n` | `retrieval.topN` (at most the candidates) |
| `rerank_id` | `retrieval.rerankModel`, when the model is imported; otherwise reported |
| `kb_ids` | `datasets`; a dataset not in the export is reported |

Any other prompt setting that is in use, and a metadata filter, are reported as unmapped.

## 7. Agents (`user_canvas`)

A graph whose `canvas_category` is not `agent_canvas` is an ingestion pipeline: it is reported and not imported. An
agent's graph (`dsl`, or its `dsl` member) holds `components`, each with `obj.component_name`, `obj.params`,
`downstream` and, inside a container, `parent_id`; the editor's `graph.nodes[].data.name` gives the nodes' names.

The converted canvas is imported as a draft through the export format of Prism-RAG agents (`prismrag.agent/1`), whose
canvas names its datasets by name; the deployment maps them to the workspace's datasets and lists what it cannot find.
The draft is checked by the canvas validator before it can be published.

### 7.1 Nodes

| Source node | Prism-RAG node | Settings |
|---|---|---|
| `Begin` | `begin` | `mode` (`conversational`, `task`, `webhook`); `prologue` → `greeting` unless `enablePrologue` is false; `inputs` → `inputs` (`line` → `text`, `paragraph`, `options` → `dropdown`, `integer`/`float` → `number`, `boolean`, `file`; any other type becomes `text`, reported) |
| `Message` | `message` | the first of `content`'s texts → `text`; a warning when there were alternatives |
| `Agent`, `LLM`, `Generate` | `agent` | `llm_id` → `model`; `sys_prompt` → `systemPrompt`; the first user prompt, or `user_prompt` → `userPrompt`; the generation settings as in section 6; `message_history_window_size` → `history`, `windowSize`; `max_retries` → `retries`; `delay_after_error` → `retryDelayMs`; `max_rounds` → `maxReflectionRounds`; tools by section 7.2 |
| `Retrieval` | `retrieval` | `query`; `dataset_ids` → `datasets`; `similarity_threshold`, `keywords_similarity_weight`, `rerank_candidates_count` or `top_k`, `top_n`, `rerank_id`, `use_kg`, `cross_languages` → `settings` |
| `Categorize` | `categorize` | `llm_id` → `model`; `query`; `category_description` → `categories` (name, description, examples split by line, without their numbers); each category's targets → edges on the category's port |
| `Switch` | `switch` | each condition → a case `case_<n>` with a group of conditions (`logical_operator` → `and`/`or`; operators: `contains`, `not contains`, `start with`, `end with`, `empty`, `not empty`, `=`, `≠`/`!=`, `>`, `<`, `≥`/`>=`, `≤`/`<=`); its targets → edges on the case's port; `end_cpn_ids` → edges on the default port |
| `UserFillUp` | `await-response` | `tips` → `prompt`; `inputs` → a form `schema` |
| `VariableAggregator` | `variable-aggregator` | the first group's variables → `sources`; further groups are reported |
| `StringTransform` | `text` | `method` `split` → `split` of `split_ref`, otherwise `merge` of `script`; `delimiters` |
| `Invoke` | `http-request` | `method`, `url`, `timeout` → `timeoutMs`, `headers`, `variables` → the query of a GET or the body of another method; a proxy is reported |

Every other node type, and every node inside a container (Iteration, Loop), is left out and reported, with the edges
that lead to it. A graph without a Begin node gets one, with a warning. Node ids become lower-case letters, digits and
underscores (`Agent:QuietFoxesRun` → `agent_quietfoxesrun`), kept apart when two would be the same.

### 7.2 Tools of an Agent node

| Source tool | Prism-RAG |
|---|---|
| `Retrieval` | the node's `datasets` |
| `TavilySearch`, `DuckDuckGo`, `Google`, `SearXNG`, `Bing` | `web_search` |
| `Wikipedia` | `wikipedia_search` |
| `ArXiv` | `arxiv_search` |
| `PubMed` | `pubmed_search` |
| `GitHub` | `github_search` |
| `Crawler`, `TavilyExtract` | `web_fetch` |
| `Email` | `send_email` |
| `ExeSQL` | `execute_sql` |
| `CodeExec` | `execute_code` |

A tool's credential is reported as needed. Any other tool, a sub-agent (`Agent` as a tool) and every MCP server are
reported as unmapped.

### 7.3 References

`{node@output}` in a text, and `node@output` as a whole value, become `{{<node id>.<output>}}`; `{sys.name}` becomes
`{{sys.name}}` and `{env.name}` becomes `{{conv.name}}`. Outputs that Prism-RAG names differently are renamed: a
Message's `content` → `text`, an Invoke's `result` → `body`, a StringTransform's `result` → `text`, a
VariableAggregator's group → `value`, a UserFillUp's field `f` → `answer.f`, a Retrieval's `json` → `results`. A
reference to a node that was left out, and a system variable Prism-RAG does not have (it has `query`, `user_id`,
`conversation_turns`, `files` and `history`), are reported.

## 8. Import options

An optional JSON file (`--options`), comments allowed:

```jsonc
{
  // Prism-RAG provider ids for source providers section 4.3 does not map, or maps differently.
  "providers": { "SomeProvider": "openai-compatible" },
  // API keys by source provider; each instance made for it gets the key. Read at run time only.
  "credentials": { "OpenAI": "<key>" }
}
```

The keys go to the deployment's secret store with the instance they belong to. They are never written to the ledger
or the report, and they are not part of a step's fingerprint. Keep the file out of version control and delete it after
the import.

## 9. The ledger and the report

Each planned step has a key made of its kind and the source's id (`dataset:<id>`, `document:<id>`, …) and a fingerprint:
a SHA-256 of what it would send, without secrets. The ledger (`prismrag-migration-ledger.json`, format
`prismrag.migration.ledger/1`) records, for each step that completed, the Prism-RAG id it made, its fingerprint and when.
It is written after every step, through a temporary file.

| The ledger has the step | Its fingerprint | The run |
|---|---|---|
| No | — | makes the resource |
| Yes | the same | leaves it as it is |
| Yes | different | brings it up to date: users, workspaces, provider instances, default models, datasets (not their embedding model), assistants and agent drafts; members, models and documents are left as they are, with a warning |

A step that fails is reported and the run goes on; the steps that need it are reported as blocked. Run the import again
after fixing the cause: what completed is not repeated. To import a resource again from scratch, delete it in Prism-RAG
and its entry in the ledger.

The report (`prismrag-migration-report.md`, and `.json` beside it) counts the steps by kind and outcome and lists the
failures, what is left to do (credentials, invitations to pass on, workspaces to transfer, passwords), every unmapped
element, what was carried over differently, and notes.
