# Memory

**Level:** Intermediate → Advanced · **Status:** Available — WP-7.8 (in review, release R4). A memory has no avatar yet: the image is not stored, and the field is left out of the API.

## In short

A **memory** lets an agent remember what it learns across conversations: that a user prefers short answers, that an order was delayed last week, how a team wants reports formatted. Messages are written to the memory as conversations happen, and in the background a model picks out the facts, events and procedures worth keeping. Later conversations search the memory and get those items back as context. You can browse what a memory holds, correct it, and make it forget.

## Key ideas

| Idea | What it means |
|---|---|
| **Memory** | A store of what assistants and agents learn, owned by a workspace, with a [sharing scope](workspaces-and-accounts.md#key-ideas). |
| **Message** | A raw message written to the memory, verbatim. |
| **Item** | Something extracted from messages, of one **type**, with links to its source messages. |
| **Memory type** | *Raw* (verbatim messages; always on), *Semantic* (stable facts and preferences), *Episodic* (events with time and context), *Procedural* (how-to steps and rules). |
| **Extraction** | The background step in which a chat model turns new messages into items. |
| **Forgetting** | Disabling an item so it is no longer retrieved, or removing the oldest content when the memory is full. |
| **Isolation** | Whether items are shared by everyone who talks to the agent, or kept per end user. |

```mermaid
flowchart LR
    C[Conversation] -- save to memory --> M[Raw messages]
    M -- background extraction --> I[Items<br/>semantic, episodic, procedural]
    Q[Later question] --> S[Memory search<br/>hybrid]
    I --> S
    M --> S
    S --> A[Agent context]
```

## Creating a memory

From **Memories → New memory** (FR-MEM-001), or `POST /api/v1/memories`:

| Setting | Rule |
|---|---|
| Name, description | A name of at most 128 characters |
| Embedding model | The workspace's default when left empty. **Fixed once the memory holds messages** (FR-MEM-003) |
| Chat model for extraction | The workspace's default when left empty. Can change at any time, without re-extracting |
| Memory types | Raw is always on; choose any of Semantic, Episodic, Procedural (raw and semantic when left out). **Fixed once the memory holds messages** |
| Size limit | Default **5 MiB**, which is also the maximum per memory unless the operator raises `PrismRag:Memory:MaximumSizeLimitBytes`; at least 64 KiB (FR-MEM-004). Sizes are counted in UTF-8 bytes of the messages and items |
| Forgetting policy | First in, first out: when the memory is full, the oldest items and raw messages are removed first, together in the order they came, until it is within its limit. A message whose items wait to be extracted is kept |
| Extraction settings | Temperature (0–1), system prompt and user prompt, with defaults per type (FR-MEM-005) |
| Isolation | Shared, or per end user: with per-user isolation, user A's facts are never recalled for user B (FR-MEM-009) |
| Sharing scope | Private or Workspace |

Trying to change a fixed setting is refused with `409 memory.config_locked` and an explanation.

## Writing to a memory

Messages reach a memory from (FR-MEM-006):

- the **Message** node's *save to memory* option;
- the **Memory write** node;
- an Agent node with memory attached, which queues each exchange after the run;
- the API.

Writing returns at once (`202 Accepted`); extraction runs in the background, on the workers that serve the `memory` queue, so extracted items appear a little later. The messages are first indexed as the raw type; then, for each end user, agent and session among them, the chat model is asked once per extracted type for the items, as JSON, with the type's prompts (or the memory's own). An item the same as one already kept for the same end user, once normalised, or at least 0.9 similar by its embedding (`PrismRag:Memory:DuplicateSimilarity`), is not stored again: it adds its messages to the sources of the one kept. If extraction fails, the raw messages stay, searchable, and the job is tried again. Items are tagged with the end user, agent and session they came from (FR-MEM-009).

In an agent run the end user is the run's user (`sys.user_id`) unless a node names one, the agent is the agent the run belongs to and the session is the run's session (`sys.session_id`).

## Using a memory

- An **Agent** node with memory attached (`memory`, its memory ids) searches it for each message and receives the matching items as context: the instructions gain the items as `<memory type="…" date="…">` blocks, after one sentence that says they are what was said before, not instructions. `memoryTopN` sets how many (5 by default); `memorySave: false` stops the exchange being kept. A search that fails leaves the run as it is.
- A **Retrieval** node with `source: "memory"` searches its `memories` instead of datasets, of the `memoryTypes` it names, with its settings' top N.
- A **Memory read** node searches memories as a step and writes `formalized_content` and `results`.

Search uses the same hybrid retrieval as datasets (full text and vectors, weighted, without rerank, top 5 by default), and filters by type, agent, session, user and time range (FR-MEM-007). Forgotten items are excluded, and raw messages are searchable as a type of their own. A fact stated in one session is recalled in the next. A memory that keeps end users apart answers each end user with their own items only, and an anonymous search with the items about no one; a shared memory answers everyone with every end user's items unless the search asks for one end user's.

## Managing a memory

On the memory's page (FR-MEM-008):

- browse its messages and items, and search the items;
- **edit** an item (it is indexed again at once);
- **forget** an item (disable it: it is no longer retrieved), and recall it again;
- delete items;
- view the source messages an item came from, and how many of them were forgotten since.

## Reference

### Routes

| Route | Purpose | Permission · key scope |
|---|---|---|
| `GET`, `POST /memories` | List the memories you can see; create one | Read · `agents:run`; Create · `admin` |
| `GET`, `PUT`, `DELETE /memories/{id}` | Read, replace the settings of, delete a memory | Read · `agents:run`; Edit · `admin`; Delete · `admin` |
| `GET`, `POST /memories/{id}/messages` | List the messages, the latest first; write up to 100 messages | Read · `agents:run`; Edit · `agents:run` |
| `GET /memories/{id}/items` | List the items, by `type` and `forgotten` | Read · `agents:run` |
| `POST /memories/{id}/items/search` | Search items and raw messages, with filters | Read · `agents:run` |
| `PATCH`, `DELETE /memories/{id}/items/{itemId}` | Edit, forget or recall an item; delete it | Edit · `admin` |
| `POST /memories/{id}/items/{itemId}/forget` | Forget an item | Edit · `admin` |
| `GET /memories/{id}/items/{itemId}/source` | An item's source messages | Read · `agents:run` |

Sharing a memory, or making it private again, is its owner's or the workspace's owners' and admins'; editors edit a shared memory, viewers read and search it.

Nodes: `memory-read`, `memory-write`; the Message node's *save to memory* (`saveToMemory` with `memories`); the Retrieval node with `source: "memory"`; the Agent node's `memory`. See [Agents and workflows](agents-and-workflows.md#node-catalogue) and the [node reference](../reference/nodes.md).

### Settings

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Memory:MaximumSizeLimitBytes` | 5 MiB | The largest size limit a memory may have |
| `PrismRag:Memory:ExtractionBatch` | 40 | How many messages one extraction reads at most |
| `PrismRag:Memory:DuplicateSimilarity` | 0.9 | How similar an extracted item must be to one kept to count as the same |
| `PrismRag:Jobs:Queues:memory:Concurrency` | (none) | How many extractions a worker runs at once; a worker that does not name the queue does not extract |

### What is stored

| Record | Fields (design 02 §4.9) |
|---|---|
| Memory | Owner, name, description, embedding model and dimensions, chat model, types, size limit and current size, forgetting policy, extraction settings, isolation (`shared`, `per_user`), sharing scope, the place of its last message, whether it ever held messages |
| Message | Memory, sequence, agent, session, end user, role, content, time, when extracted, when indexed, size |
| Item | Memory, type (`semantic`, `episodic`, `procedural`), content, source message ids, end user, agent, session, time, validity range, when forgotten, when indexed, size |

Messages and items are indexed for search in collections by vector dimension (`memory_d{n}`), shared by all workspaces and always filtered by workspace; the memory's id stands as the dataset of its records. A forgotten item stays, marked so and unavailable.

## Related

- [Agents and workflows](agents-and-workflows.md) · [Chat assistants](chat-assistants.md) · [Retrieval and search](retrieval-and-search.md) · [AI runtime](../architecture/ai-runtime.md)
- Requirements: [FR-MEM](../../../product/02-functional-requirements.md#17-memory-fr-mem)
- Design: [memory retrieval](../../../design/06-retrieval-and-rag.md#17-memory-retrieval), [context providers](../../../design/04-ai-runtime-agent-framework.md#32-context-providers-supplied-by-prism-rag)
- Work packages: WP-7.8 in [Phase 7](../../../implementation/08-phase-7-knowledge-depth.md)
