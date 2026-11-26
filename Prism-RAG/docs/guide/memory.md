# Memory

**Level:** Intermediate → Advanced · **Status:** Designed — arrives with WP-7.8 (release R4). Nothing on this page can be used yet.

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

From **Memory → New** (FR-MEM-001):

| Setting | Rule |
|---|---|
| Name, avatar, description | |
| Embedding model | **Fixed once the memory holds messages** (FR-MEM-003) |
| Chat model for extraction | Can change at any time, without re-extracting |
| Memory types | Raw is always on; choose any of Semantic, Episodic, Procedural. **Fixed once the memory holds messages** |
| Size limit | Default **5 MiB**, which is also the maximum per memory unless the operator raises it (FR-MEM-004) |
| Forgetting policy | First in, first out: when the memory is full, the oldest items and raw messages are removed first |
| Extraction settings | Temperature (0–1), system prompt and user prompt, with defaults per type (FR-MEM-005) |
| Isolation | Shared, or per end user: with per-user isolation, user A's facts are never recalled for user B (FR-MEM-009) |
| Sharing scope | Private or Workspace |

Trying to change a fixed setting is refused with an explanation.

## Writing to a memory

Messages reach a memory from (FR-MEM-006):

- the **Message** node's *save to memory* option;
- the **Memory write** node;
- an Agent node with memory attached, which queues each exchange after the run;
- the API.

Writing returns at once; extraction runs in the background, so extracted items appear a little later. Extraction compares new items with existing ones and does not store a near-duplicate fact twice. If extraction fails, the raw messages stay and it is retried. Items are tagged with the user and agent they came from (FR-MEM-009).

## Using a memory

- An **Agent** node with memory attached searches it for each message and receives the matching items as context (an automatic memory context).
- A **Retrieval** node can use a memory as its source instead of datasets.
- A **Memory read** node searches a memory as a step.

Search uses the same hybrid retrieval as datasets (without rerank by default, top 5), and filters by type, agent, session, user and time range (FR-MEM-007). Forgotten items are excluded, and raw messages are searchable as a type of their own. A fact stated in one session is recalled in the next.

## Managing a memory

On the memory's page (FR-MEM-008):

- browse and search its messages and items;
- **edit** an item;
- **forget** an item (disable it: it is no longer retrieved);
- delete items;
- view the source message an item came from.

## Reference

### Designed routes (WP-7.8)

| Route | Purpose |
|---|---|
| `/memories` | Create, list, read, update, delete |
| `/memories/{id}/messages` | Messages |
| `/memories/{id}/items` | List, search, edit, forget, delete items |
| `/memories/{id}/items/{itemId}/source` | An item's source message |

Nodes: `memory-read`, `memory-write`; the Message node's *save to memory*; the Retrieval node with a memory source. See [Agents and workflows](agents-and-workflows.md#node-catalogue).

### What is stored

| Record | Fields (design 02 §4.9) |
|---|---|
| Memory | Owner, name, description, avatar, embedding model and dimensions, chat model, types, size limit and current size, forgetting policy, extraction settings, isolation (`shared`, `per_user`), sharing scope |
| Message | Memory, sequence, agent, session, end user, role, content, time, when extracted, size |
| Item | Memory, type (`semantic`, `episodic`, `procedural`), content, source message ids, end user, validity range, when forgotten, size |

Items are indexed for search in collections by vector dimension (`memory_d{n}`), shared by all workspaces and always filtered by workspace.

## Related

- [Agents and workflows](agents-and-workflows.md) · [Chat assistants](chat-assistants.md) · [Retrieval and search](retrieval-and-search.md) · [AI runtime](../architecture/ai-runtime.md)
- Requirements: [FR-MEM](../../../product/02-functional-requirements.md#17-memory-fr-mem)
- Design: [memory retrieval](../../../design/06-retrieval-and-rag.md#17-memory-retrieval), [context providers](../../../design/04-ai-runtime-agent-framework.md#32-context-providers-supplied-by-prism-rag)
- Work packages: WP-7.8 in [Phase 7](../../../implementation/08-phase-7-knowledge-depth.md)
