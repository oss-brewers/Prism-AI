# Memory

**Level:** Intermediate → Advanced · **Status:** Built (the platform's memory, with the end-user index on subjects in C6.4 and forgetting a user in C6.4); component tests that need PostgreSQL ran in C7.4 and pass

## In short

A **memory** is episodic context: what was said in conversations, and what is worth keeping from it. A caller — an agent of Prism-Agents, an assistant in Prism AI Studio, any application — writes messages to a memory as its conversations happen; in the background a model picks out the facts, events and procedures worth keeping, as **items**; later the caller searches the memory and gets those items back as context. A memory can be browsed, corrected and told to forget, and an end user can be forgotten across every memory of the tenant.

Prism-RAG keeps the memory, not the conversation: the conversations themselves, and when to read or write a memory, are the caller's.

## Key ideas

| Idea | What it means |
|---|---|
| **Memory** | A store of what a caller's conversations taught it, owned by a subject of a tenant, readable by its owner, its grantees, and callers with a tenant-wide read permission. |
| **Message** | A raw message written to the memory, verbatim. |
| **Item** | Something extracted from messages, of one **type**, with links to its source messages. |
| **Memory type** | *Raw* (verbatim messages; always on), *Semantic* (stable facts and preferences), *Episodic* (events with time and context), *Procedural* (how-to steps and rules). |
| **Extraction** | The background step in which a chat model turns new messages into items. |
| **Forgetting** | Disabling an item so it is no longer retrieved, or removing the oldest content when the memory is full. |
| **End user** | The subject a message is about, as the caller names it (`endUser`). Items are indexed by it, so a memory can keep end users apart and an end user can be forgotten. |
| **Isolation** | Whether items are shared by every end user the memory's messages are about, or kept per end user. |

## Creating a memory

With `POST /rag/v1/memories`:

| Setting | Rule |
|---|---|
| Name, description | A name of at most 128 characters |
| Embedding model | A model target; the tenant's default embedding model when left empty. **Fixed once the memory holds messages** |
| Chat model for extraction | A model target; the default for the feature `memory.extract` when left empty. Can change at any time, without re-extracting |
| Memory types | Raw is always on; choose any of Semantic, Episodic, Procedural (raw and semantic when left out). **Fixed once the memory holds messages** |
| Size limit | Default **5 MiB**, which is also the maximum per memory unless the operator raises `Prism:Rag:Memory:MaximumSizeLimitBytes`; at least 64 KiB. Sizes are counted in UTF-8 bytes of the messages and items |
| Forgetting policy | First in, first out: when the memory is full, the oldest items and raw messages are removed first, together in the order they came, until it is within its limit. A message whose items wait to be extracted is kept |
| Extraction settings | Temperature (0–1), system prompt and user prompt, with defaults per type; the defaults are those of the built-in extraction template `builtin/memory-items` and its skill |
| Isolation | Shared, or per end user: with per-user isolation, user A's facts are never recalled for user B |
| Sharing scope | `private` (the default) or shared with the tenant (`workspace` on the wire); grants give it to subjects and groups (`/rag/v1/memories/{id}/grants`) |

Trying to change a fixed setting is refused with `409 memory.config_locked` and an explanation.

## Writing to a memory

Messages reach a memory through `POST /rag/v1/memories/{id}/messages` (up to 100 at a time, each with `role`, `content`, and optionally `agentId`, `sessionId`, `endUser` and `at`), or through the MCP tool `write_memory`. In the suite, Prism-Agents writes each exchange of an agent with memory attached.

Writing returns at once (`202 Accepted`); extraction runs in the background, on the workers that serve the `memory` queue, so extracted items appear a little later. The messages are first indexed as the raw type; then, for each end user, agent and session among them, the chat model is asked once per extracted type for the items, as JSON, with the type's prompts (or the memory's own). An item the same as one already kept for the same end user, once normalised, or at least 0.9 similar by its embedding (`Prism:Rag:Memory:DuplicateSimilarity`), is not stored again: it adds its messages to the sources of the one kept. If extraction fails, the raw messages stay, searchable, and the job is tried again. Items are tagged with the end user, agent and session they came from, as the caller named them.

## Using a memory

`POST /rag/v1/memories/{id}/items/search` (or the MCP tool `search_memory`) takes a `query` and optional filters: `types`, `agentId`, `sessionId`, `endUser`, a time range `from` and `to`, and `topN` (5 by default, at most 50). A caller puts the items it gets into its own prompt; Prism-Agents, for example, gives them to its model as `<memory type="…" date="…">` blocks after a sentence that says they are what was said before, not instructions.

Search uses the same hybrid retrieval as datasets (full text and vectors, weighted, without rerank, top 5 by default), and filters by type, agent, session, end user and time range. Forgotten items are excluded, and raw messages are searchable as a type of their own. A fact stated in one session is recalled in the next. A memory that keeps end users apart answers each end user with their own items only, and an anonymous search with the items about no one; a shared memory answers everyone with every end user's items unless the search asks for one end user's.

## Managing a memory

Through the API:

- browse its messages and items, and search the items;
- **edit** an item (it is indexed again at once);
- **forget** an item (disable it: it is no longer retrieved), and recall it again;
- delete items;
- view the source messages an item came from, and how many of them were forgotten since.

### Forgetting an end user

`DELETE /rag/v1/memories/users/{subject}` forgets an end user across every memory of the tenant: their messages and items, and their messages among the sources of other users' items. The user themselves may call it, or a tenant administrator. It answers what it removed in each memory and in total; a second call reports zeros. It runs in the request for now; forgetting a user with more than 10,000 rows as a resumable operation is not yet given to a work package.

## Reference

### Routes

| Route | Purpose |
|---|---|
| `GET`, `POST /rag/v1/memories` | List the memories the caller can read; create one |
| `GET`, `PUT`, `DELETE /rag/v1/memories/{id}` | Read, replace the settings of, delete a memory |
| `GET`, `POST /rag/v1/memories/{id}/messages` | List the messages, the latest first; write up to 100 messages |
| `GET /rag/v1/memories/{id}/items` | List the items, by `type` and `forgotten` |
| `POST /rag/v1/memories/{id}/items/search` | Search items and raw messages, with filters |
| `PATCH`, `DELETE /rag/v1/memories/{id}/items/{itemId}` | Edit, forget or recall an item; delete it |
| `POST /rag/v1/memories/{id}/items/{itemId}/forget` | Forget an item |
| `GET /rag/v1/memories/{id}/items/{itemId}/source` | An item's source messages |
| `GET`, `POST`, `DELETE /rag/v1/memories/{id}/grants…` | A memory's grants |
| `DELETE /rag/v1/memories/users/{subject}` | Forget an end user across the tenant's memories |

Reading and searching a memory needs read access to it; writing messages needs edit access (and, for an API key, the scope `agents:run`); creating one needs `rag.knowledge.create`. A memory the caller may not read answers `404`.

### Settings

| Key | Default | Meaning |
|---|---|---|
| `Prism:Rag:Memory:MaximumSizeLimitBytes` | 5 MiB | The largest size limit a memory may have |
| `Prism:Rag:Memory:ExtractionBatch` | 40 | How many messages one extraction reads at most |
| `Prism:Rag:Memory:DuplicateSimilarity` | 0.9 | How similar an extracted item must be to one kept to count as the same |
| `Prism:Rag:Jobs:Queues:memory:Concurrency` | (none) | How many extractions a worker runs at once; a worker that does not name the queue does not extract |

### What is stored

| Record | Fields |
|---|---|
| Memory | Owner (a subject), name, description, embedding model and dimensions, chat model, types, size limit and current size, forgetting policy, extraction settings, isolation (`shared`, `per_user`), sharing scope, the place of its last message, whether it ever held messages |
| Message | Memory, sequence, agent, session, end user, role, content, time, when extracted, when indexed, size |
| Item | Memory, type (`semantic`, `episodic`, `procedural`), content, source message ids, end user, agent, session, time, validity range, when forgotten, when indexed, size |

Messages and items are indexed for search in collections by vector dimension (`memory_d{n}`), shared by all tenants and always filtered by tenant; the memory's id stands as the dataset of its records. A forgotten item stays, marked so and unavailable.

## Related

- [Retrieval and search](retrieval-and-search.md) · [Tools and the MCP server](tools-and-mcp.md) · [Access and API keys](access-and-api-keys.md) · [Templates and skills](templates-and-skills.md) (the `builtin/memory-items` extraction)
- Design: [compiled knowledge and memory](../../../design/design/06-compiled-knowledge-and-memory.md); low-level design [L07, section 5](../../../design/low-level-design/L07-compilation-graph-and-memory.md)
