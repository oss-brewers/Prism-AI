# Node reference

**Level:** Intermediate → Advanced · **Status:** Available now — generated from the node types' descriptors; a test fails when this page and the catalogue differ

## In short

Every node type a canvas can use, as the catalogue (`GET /api/v1/catalog/nodes`) describes it: what it does, the ports an edge leaves from, the values later nodes reference as `{{nodeId.name}}`, and its settings. A container's body reads its own variables as `{{loop.name}}` or `{{item.name}}`.

## Agent canvases

### Agent (`agent`)

Answers with a model, its tools, other agents and the datasets it is given.

It is may wait for a person: approval.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `content` | string | The answer. |
| `structured` | any | The answer as JSON, when the node has an output schema. |
| `usage` | object | The model tokens, its sub-agents' included. |
| `references` | object | The answer's citations and the sources they point to. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `model` | string | no | Model; names a model |
| `generation` | object | no |  |
| `systemPrompt` | string | no | System prompt |
| `userPrompt` | string | no | User prompt |
| `tools` | array | no | Tools; names a tool |
| `toolSettings` | object | no | Settings of the tools, by name |
| `mcpTools` | array | no | MCP tools |
| `subAgents` | array | no | Agents it may call |
| `datasets` | array | no | Datasets; names a dataset |
| `retrieval` | object | no | Retrieval settings |
| `memory` | array | no | Memories; names a memory |
| `memoryTopN` | integer | no | Memories recalled |
| `memorySave` | boolean | no | Save the exchange to the memories |
| `skillSpaces` | array | no | Skill spaces; names a skill_space |
| `history` | boolean | no | Include the conversation |
| `compaction` | string | no | one of `automatic`, `window`, `off` |
| `windowSize` | integer | no | Message window |
| `maxReflectionRounds` | integer | no |  |
| `retries` | integer | no |  |
| `retryDelayMs` | integer | no |  |
| `toolTimeoutMs` | integer | no |  |
| `citations` | boolean | no |  |
| `outputSchema` | object | no | Structured output |

### Await response (`await-response`)

Asks the user, and waits for the answer.

It is may wait for a person: input.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `answer` | any | The reply: text, or the form's values. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `prompt` | string | yes | Question |
| `schema` | object | no | Form |

### Begin (`begin`)

Starts the agent: its mode, its greeting and the form a run is started with.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `query` | string | The user's message. |
| `files` | array | The files of the run. |
| `mode` | string | conversational, task or webhook. |
| `greeting` | string | The greeting. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `mode` | string | no | Mode; one of `conversational`, `task`, `webhook` |
| `greeting` | string | no | Greeting |
| `inputs` | array | no | Form |

### Categorize (`categorize`)

Routes by the category a model chooses for a text.

**Ports:** `default` (message), one per item of `categories`, by its name

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `category_name` | string | The category chosen, or default. |
| `scores` | object | Each category's score, with a decision model. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `model` | string | no | Model; names a model |
| `decisionModel` | string | no | Decision model; names a model |
| `query` | string | no | Text |
| `instructions` | string | no | Instructions |
| `categories` | array | yes | Categories |

### Code (`code`)

Runs Python or JavaScript in the sandbox and hands on what it returns.

It is runs code in the operator's sandbox.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `result` | any | The value the code returned. |
| `stdout` | string | What the code printed. |
| `stderr` | string | What the code wrote to standard error. |
| `files` | array | The files the code left, as attachments. |

And one value per item of `outputs`, by its name and type.

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `language` | string | yes | Language; one of `python`, `javascript` |
| `code` | string | yes | Code; Python: def main(**inputs) returns the result. JavaScript: function main(inputs). Input files are in /work/in; files left in the working folder come back. |
| `inputs` | object | no | Inputs |
| `outputs` | array | no | Outputs |
| `files` | array | no | Files |
| `timeoutSeconds` | integer | no |  |
| `allowNetwork` | boolean | no |  |

### Data operations (`data-operations`)

Selects, removes, renames or sets the keys of objects, or keeps those that meet conditions.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `result` | object | The object or array after the operation. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `operation` | string | yes | Operation; one of `select`, `remove`, `rename`, `append`, `filter` |
| `input` | any | yes | Object or array of objects |
| `keys` | array | no | Keys |
| `mapping` | object | no | New names, by key |
| `values` | object | no | Values to set |
| `conditions` | array | no | Conditions |
| `logic` | string | no | How the conditions combine; one of `and`, `or` |

### Document generator (`document-generator`)

Writes content into a PDF, DOCX, XLSX, HTML, Markdown or text file, kept as an attachment.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `file` | object | The file: its name, media type, blob key and size. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `format` | string | yes | Format; one of `pdf`, `docx`, `xlsx`, `html`, `markdown`, `txt` |
| `fileName` | string | no | File name, without its extension |
| `content` | string | yes | Content, with references to variables |
| `rows` | any | no | Rows of the sheet, for XLSX |

### HTTP request (`http-request`)

Calls a web address and hands on its answer.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `status` | number | The answer's status code. |
| `headers` | object | The answer's headers. |
| `body` | any | The answer's body: JSON when it is, text otherwise. |
| `truncated` | boolean | Whether the body was cut at the size limit. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `method` | string | no | one of `GET`, `POST`, `PUT`, `PATCH`, `DELETE`, `HEAD` |
| `url` | string | yes | Address |
| `headers` | object | no |  |
| `query` | object | no |  |
| `body` | any | no | Body |
| `timeoutMs` | integer | no |  |
| `maxBytes` | integer | no |  |
| `responseType` | string | no | one of `auto`, `json`, `text` |

### Iteration (`iteration`)

Runs its steps for each item of a list and collects what each gives.

It is a container: its body is a graph of its own.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `errors` | array | The items that failed, with collect. |

**Its body reads (`{{item.…}}`):**

| Value | Type | Holds |
|---|---|---|
| `item` | any | The item. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `items` | any | yes | Items |
| `maxConcurrency` | integer | no | At once |
| `onItemFailure` | string | no | one of `fail`, `collect` |
| `outputs` | array | no | Outputs |

### List operations (`list-operations`)

Filters, sorts, takes the first or last items of, or deduplicates a list.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `items` | array | The list after the operation. |
| `count` | number | How many items it has. |
| `first` | object | Its first item. |
| `last` | object | Its last item. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `operation` | string | yes | Operation; one of `filter`, `sort`, `take`, `deduplicate` |
| `items` | any | yes | List |
| `conditions` | array | no | Conditions |
| `logic` | string | no | How the conditions combine; one of `and`, `or` |
| `key` | string | no | Field to sort or deduplicate by |
| `order` | string | no | Order; one of `ascending`, `descending` |
| `count` | integer | no | How many to take |
| `from` | string | no | Take from; one of `first`, `last` |

### Loop (`loop`)

Runs its steps again until a condition is met or a count is reached.

It is a container: its body is a graph of its own.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `count` | number | The rounds the loop ran. |

And one value per item of `variables`, by its name and type.

**Its body reads (`{{loop.…}}`):**

| Value | Type | Holds |
|---|---|---|
| `index` | number | The round, from 0. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `variables` | array | no | Loop variables |
| `maxCount` | integer | yes | Most rounds; default `10` |
| `until` | object | no | Stop when |

### Memory read (`memory-read`)

Searches memories for what was said or learnt before.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `formalized_content` | string | The memories as a model is given them. |
| `results` | array | The memories found, with their types and scores. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `memories` | array | yes | Memories; names a memory |
| `query` | string | no | Text |
| `types` | array | no | Types |
| `topN` | integer | no | Results |
| `endUser` | string | no | End user |

### Memory write (`memory-write`)

Saves a message to memories, which learn from it in the background.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `messages` | array | The ids of the messages kept. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `memories` | array | yes | Memories; names a memory |
| `content` | string | yes | Text |
| `role` | string | no | Said by; one of `user`, `assistant` |
| `endUser` | string | no | End user |

### Message (`message`)

Answers with a text, which may hold references, and files.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `text` | string | The text sent. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `text` | string | yes | Text |
| `attachments` | array | no | Files |
| `saveToMemory` | boolean | no | Save to memory |
| `memories` | array | no | Memories; names a memory |

### Multi-agent (`multi-agent`)

Runs published agents in sequence, all at once, or hands the question to the one best suited.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `text` | string | The answer: the last agent's, every agent's, or the chosen agent's. |
| `answers` | array | Each agent's answer, in order. |
| `chosen` | string | The agent a hand-off chose. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `mode` | string | yes | Arrangement; one of `sequential`, `concurrent`, `handoff` |
| `agents` | array | yes | Agents; names a agent |
| `question` | string | no | Question; default `"{{sys.query}}"` |
| `history` | string | no | Conversation so far, handed over with the question |
| `model` | string | no | Model that chooses the agent, for a hand-off |

### Parallel (`parallel`)

Runs its branches at once and goes on when all have finished.

It is a container: its body is a graph of its own.

**Ports:** `default` (message)

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `outputs` | array | no | Outputs |

### Retrieval (`retrieval`)

Searches datasets for the passages that answer a text.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `formalized_content` | string | The passages as a model is given them, numbered for citations. |
| `results` | array | The passages with their documents and scores. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `query` | string | no | Text |
| `datasets` | array | no | Datasets; names a dataset |
| `source` | string | no | Search; one of `datasets`, `memory` |
| `memories` | array | no | Memories; names a memory |
| `memoryTypes` | array | no | Memory types |
| `settings` | object | no | Retrieval settings |

### Switch (`switch`)

Goes on by the first case whose condition holds, or by default.

**Ports:** `default` (message), one per item of `cases`, by its name

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `case` | string | The case that held, or default. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `cases` | array | yes | Cases |

### Text (`text`)

Splits a text by delimiters, or merges values into a text by a template.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `items` | array | The parts of a split. |
| `text` | string | The merged text. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `operation` | string | yes | Operation; one of `split`, `merge` |
| `text` | string | yes | Text |
| `delimiters` | array | no | Delimiters |
| `removeEmpty` | boolean | no | Leave out empty parts |

### Tool (`tool`)

Calls one tool with the arguments given.

It is may wait for a person: approval.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `result` | any | What the tool returned. |
| `approved` | boolean | False when its call was rejected. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `tool` | string | yes | Tool; names a tool |
| `settings` | object | no | Settings |
| `arguments` | object | no | Arguments |

### Variable aggregator (`variable-aggregator`)

Takes the first value that the branch which ran gave.

**Ports:** `default` (message)

**Writes:**

| Value | Type | Holds |
|---|---|---|
| `value` | any | The first value given. |

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `sources` | array | yes | Sources |

### Variable assigner (`variable-assigner`)

Changes conversation and loop variables.

**Ports:** `default` (message)

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `assignments` | array | yes | Changes |

## Ingestion pipelines

### Begin (`begin`)

**Ports:** none

**Settings:** none.

### Compiler (`compiler`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `templateGroup` | string | yes | Template group; The id of the compilation template group whose kinds this pipeline compiles |
| `chatModel` | string | no | Chat model; model@instance@provider; the workspace's default chat model when not set |

### Indexer (`indexer`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `filenameWeight` | number | no | Weight of the file name; default `0.1` |
| `embeddedFields` | array | no | Fields embedded with the text |

### Parser (`parser`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `parserId` | string | no | Parser; A parser to use instead of the one the file's format selects |
| `pageRanges` | string | no | Pages; Pages to read, such as 1-3,7; every page when empty |
| `removeHeadersAndFooters` | boolean | no | Remove headers and footers; default `true` |
| `maximumPages` | integer | no | Most pages |
| `ocr` | boolean | no | Recognise the text of images; default `true` |
| `vision` | object | no | Vision enhancement |
| `speechModel` | string | no | Speech-to-text model |

### Title chunker (`chunker.title`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `chunker` | string | no | Chunker; one of `token`, `one`, `title`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`; default `"token"` |
| `chunkSize` | integer | no | Chunk size (tokens); default `512` |
| `overlapPercent` | integer | no | Overlap (%); default `0` |
| `delimiters` | string | no | Delimiters |
| `tableContextWindow` | integer | no | default `0` |
| `imageContextWindow` | integer | no | default `0` |
| `childDelimiters` | string | no | Child delimiters |
| `mode` | string | no | Title chunker mode; one of `hierarchy`, `group` |
| `level` | integer or string | no | Title chunker level |
| `separateParentContent` | boolean | no |  |
| `globalContext` | boolean | no |  |
| `globalContextTokens` | integer | no |  |
| `ruleSets` | array | no |  |
| `customRuleSets` | object | no |  |
| `minimumMatches` | integer | no |  |
| `forceRules` | boolean | no |  |
| `qaDelimiter` | string | no | Between a question and its answer |
| `columnRoles` | object | no | Column roles |

### Token chunker (`chunker.token`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `chunker` | string | no | Chunker; one of `token`, `one`, `title`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`; default `"token"` |
| `chunkSize` | integer | no | Chunk size (tokens); default `512` |
| `overlapPercent` | integer | no | Overlap (%); default `0` |
| `delimiters` | string | no | Delimiters |
| `tableContextWindow` | integer | no | default `0` |
| `imageContextWindow` | integer | no | default `0` |
| `childDelimiters` | string | no | Child delimiters |
| `mode` | string | no | Title chunker mode; one of `hierarchy`, `group` |
| `level` | integer or string | no | Title chunker level |
| `separateParentContent` | boolean | no |  |
| `globalContext` | boolean | no |  |
| `globalContextTokens` | integer | no |  |
| `ruleSets` | array | no |  |
| `customRuleSets` | object | no |  |
| `minimumMatches` | integer | no |  |
| `forceRules` | boolean | no |  |
| `qaDelimiter` | string | no | Between a question and its answer |
| `columnRoles` | object | no | Column roles |

### Transformer (`transformer`)

**Ports:** none

**Settings:**

| Setting | Type | Required | What it is |
|---|---|---|---|
| `model` | string | no | Chat model; model@instance@provider; the workspace's default chat model when not set |
| `required` | boolean | no | Fail the run when an enrichment fails; default `false` |
| `batchSize` | integer | no | default `16` |
| `batchCharacters` | integer | no | default `24000` |
| `concurrency` | integer | no | default `4` |
| `keywords` | object | no |  |
| `questions` | object | no |  |
| `tags` | object | no |  |
| `summary` | object | no |  |
| `metadata` | object | no |  |

