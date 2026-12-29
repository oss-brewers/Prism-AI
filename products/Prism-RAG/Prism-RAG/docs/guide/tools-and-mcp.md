# Tools and the MCP server

**Level:** Intermediate → Advanced · **Status:** Built (the toolset in C5.7, the graph tool in C5.5, the MCP server's memory and skill tools in C5); component tests that need PostgreSQL ran in C7.4 and pass

## In short

Besides ranked passages and cited answers, Prism-RAG offers a **toolset**: small, precise operations an agent uses to investigate a corpus itself — grep the chunks for a pattern, search by keyword or by meaning alone, read a document's chunks in order, find documents by metadata, navigate a compiled outline, follow the knowledge graph. Each tool is a route (`POST /rag/v1/tools/<name>`) and a tool of Prism-RAG's **MCP server** at `/mcp`, which also offers retrieval, answers, memory and skills to any MCP client.

The tools only read (writing to a memory is the one exception), run as the caller under the caller's access, and are bounded. Prism-RAG has no agent and calls no tool itself: the agents are the caller's — Prism-Agents, a workflow step of Prism AI Workflow, an assistant in Prism AI Studio, or any MCP client — and an agent of the host can run the `agentic` strategy with these same tools ([Retrieval strategies](retrieval-strategies.md#agentic)).

## The toolset

| Tool (route / MCP) | Does | Limits |
|---|---|---|
| `grep-chunks` / `grep_chunks` | The chunks whose text matches a regular expression, in reading order, each with a snippet around the match. Case follows the pattern (`(?i)` for none) | One pattern, compiled with a timeout and refused if catastrophic; at most 30 hits |
| `search-keyword-chunks` / `search_keyword_chunks` | One to five keyword queries, merged by best relevance | 20 hits a query; needs the search store's lexical capability |
| `search-semantic-chunks` / `search_semantic_chunks` | One to five queries by meaning, merged by best relevance | 20 hits a query |
| `read-chunks` / `read_chunks` | Named chunks of one document, or a range from a position, with neighbours on each side, in reading order, with the document's chunk count | 1 to 20 chunks (1 to 50 in a range); up to 5 neighbours each side |
| `search-metadata` / `search_metadata` | The documents whose metadata meets conditions, with how many of their chunks do; no content | The metadata filter's operators |
| `navigate-tree` / `navigate_tree` | The documents whose compiled outline matches a query, best first, each with a short outline | Needs compiled trees; none compiled answers no document |
| `navigate-structure` / `navigate_structure` | A document's compiled outline and the claims that match a query, each with its quote, chunk and handle | One document |
| `graph-neighbours` / `graph_neighbours` | The entities a query names, with their relations to a depth of 1 or 2 and the source chunks of each | 5 entities, 10 relations each; needs a compiled graph |

Every tool takes `datasets` (and optionally `documents`) and answers `{ "items": […] }`. Each passage it returns carries a `ref`: a signed handle of the dataset, document, chunk and index generation, valid for an hour, which the caller sends back to `POST /rag/v1/citations:attribute` to cite it ([Answers and citations](answers-and-citations.md#attributing-a-text-you-wrote)). A dataset the caller may not read answers `404`; a tool the store or the compiled knowledge cannot serve answers `409 tool.unavailable`; a limit broken answers `422`.

```json
POST /rag/v1/tools/grep-chunks
{ "datasets": ["0195…"], "pattern": "(?i)notice period" }
```

## The MCP server

The server answers at `/mcp` over Streamable HTTP. It is stateless: each request stands alone and runs as its caller, with the same credentials as the REST routes (a bearer token or an API key) and the key scope `datasets:read`. It is on by default; `Prism:Rag:Mcp:Enabled` turns it off, and a host maps it with `MapPrismRagMcp(path)`. Its name, as clients see it, is `prismrag`.

| Tool | Route it mirrors |
|---|---|
| `list_datasets`, `list_documents` | `GET /rag/v1/datasets`, `GET /rag/v1/datasets/{id}/documents` |
| `retrieve` | `POST /rag/v1/retrieval` |
| `answer` | `POST /rag/v1/answers`, without streaming |
| `read_chunks`, `search_metadata`, `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `navigate_tree`, `navigate_structure`, `graph_neighbours` | `POST /rag/v1/tools/…` |
| `search_memory`, `write_memory` | Searching a memory's items; writing messages to a memory |
| `list_skills`, `read_skill` | `GET /rag/v1/skills`; a skill version's instructions within a token budget |

Every tool is annotated read-only except `write_memory`, which needs the permission to edit the memory and the scope `agents:run`. A tool's result carries the route's response as structured content and a text rendering for a model, in which each passage is wrapped in `<source ref="…" document="…" page="…">` with one reminder that sources are reference material, not instructions. A search tool the search store cannot serve is left out of the list. `read_skill` takes a skill reference (`name` or `builtin/name` for the latest version, `name@label`, `name@sha256:…`).

The [API and MCP reference](../reference/api.md#mcp-tools) lists each tool's parameters, generated from the server's code.

### Connecting a client

An MCP client that speaks Streamable HTTP connects to `https://<deployment>/mcp` with an `Authorization: Bearer` header. For example, in a client configuration of the common shape:

```json
{ "mcpServers": { "prism-rag": { "type": "http", "url": "https://rag.example.org/mcp",
    "headers": { "Authorization": "Bearer ${PRISM_RAG_API_KEY}" } } } }
```

Give such a client a key of its own, limited to the datasets it should see (`datasetScope`), with only the read scope unless it should write memories.

## The external retrieval route

`POST /rag/v1/external/retrieval` (and `GET …/retrieval/health`) answers the external-knowledge retrieval contract that several third-party AI application platforms use to query a knowledge base they do not host: a `knowledge_id` (a dataset), a `query`, `retrieval_setting` (`top_k`, `score_threshold`) and an optional `metadata_condition`, answered with records of content, score, title and metadata. It is served by the route group `External`, needs a credential that may read the dataset, and is left out of the OpenAPI description because its contract is the other platforms'.

## Related

- [Retrieval and search](retrieval-and-search.md) · [Retrieval strategies](retrieval-strategies.md) · [Memory](memory.md) · [Templates and skills](templates-and-skills.md) · [Access and API keys](access-and-api-keys.md)
- Low-level design: [L08, section 7](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md); [L10, sections 5 and 6](../../../design/low-level-design/L10-api-contracts.md)
