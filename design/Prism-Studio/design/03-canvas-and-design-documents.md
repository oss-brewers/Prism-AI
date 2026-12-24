# 03 — Canvas and Design Documents

What a builder can draw, how it is stored, and how it is checked. The canvas language is the one Prism-RAG had (its design 04, section 4), moved to `Prism.Studio.Canvas` and extended from two kinds of canvas to four.

## 1. The document

One JSON document for each design, whatever its kind.

```json
{
  "schemaVersion": "2.0",
  "kind": "flow",
  "settings": { "limits": { "maxSteps": 200, "maxMinutes": 30 } },
  "variables": {
    "conversation": [ { "key": "ticket", "type": "object", "default": null } ],
    "environment":  [ { "key": "crmKey", "secret": true, "credential": "crm-api" } ]
  },
  "nodes": [
    { "id": "begin", "type": "begin", "name": "Start", "config": { "mode": "conversational" } },
    { "id": "triage", "type": "agent", "name": "Triage",
      "config": { "design": "triage-agent", "onError": { "retries": 1, "delayMs": 500, "action": "branch" } } }
  ],
  "edges": [ { "from": "begin", "to": "triage" } ],
  "layout": { "begin": { "x": 0, "y": 0 }, "triage": { "x": 260, "y": 0 } }
}
```

| Property | Rule |
|---|---|
| `schemaVersion` | `2.0`. A document of `1.0` is upgraded when it is opened (section 9) |
| `kind` | `agent`, `team`, `flow` or `context`. It never changes |
| `settings` | What belongs to the design as a whole: limits, a team's pattern, a context layer's binding. Its schema depends on the kind. New in 2.0 |
| `variables` | Conversation variables by `key`, typed, with defaults; environment entries by `key`, of which a secret holds a credential's name and never a value |
| `nodes` | `id` (unique in the document, a slug), `type` (a catalogue type), `name`, `config` (valid against the type's schema; it holds `onError` where the node has an error policy), `body` (a nested graph, for a container) |
| `edges` | `from`, `to`, `port`. Without a port the edge leaves by `default`. The error port is `error`. A port is named by the type, or derived from the node's configuration, as a switch's cases are |
| `layout` | Positions. It never affects behaviour and is left out of the document's hash |
| Unknown properties | Kept as they are, so that a document written by a newer client survives an older one |

The canonical form is the document with keys sorted, `layout` removed and numbers normalised. Its SHA-256 is the document's hash: the one drafts are saved against and versions are identified by.

## 2. The four kinds

```mermaid
flowchart LR
    subgraph k1["agent"]
        H((Agent)) --- T1[tool]
        H --- K1[knowledge]
        H --- G1[guardrail]
        H --- S1[skill]
    end
    subgraph k2["team"]
        L[lead] --> M1[member]
        L --> M2[member]
    end
    subgraph k3["flow"]
        B[begin] --> A[agent] --> SW{switch}
        SW --> AP[approval]
        SW --> MS[message]
    end
    subgraph k4["context"]
        SRC[source] --> P[parse] --> C[chunk] --> E[extract] --> I[index]
        ST[strategy] -.- I
    end
```

*Figure 1. The shape of each kind.*

| Kind | Structure the validator enforces | Compiles to |
|---|---|---|
| `agent` | A star: exactly one `agent` node, and attachments connected to its ports. No attachment connects to another | An agent plan |
| `team` | Members and the connections its pattern allows (section 5) | Agent plans, or a flow plan |
| `flow` | A directed graph from one `begin`. A cycle is allowed only inside a `loop` container | A flow plan |
| `context` | Two lanes. Ingestion: sources, then for each route the stages in their fixed order, at most one of each. Retrieval: one or more strategies. No connection crosses the lanes | Templates of Prism-RAG |

In Prism-RAG the kind `agent` was a graph of steps that held agent nodes, and the kind `pipeline` was an ingestion pipeline. They are the kinds `flow` and `context` here. The kinds `agent` and `team` are new.

## 3. The node catalogue

The client holds no list of node types. It asks `GET /catalog/nodes?kind=…` and draws what it is given.

```json
{
  "typeId": "switch", "typeVersion": "1",
  "kinds": ["flow"], "category": "logic", "role": "step", "provider": "studio",
  "displayName": "Switch", "description": "Chooses a branch by rules.",
  "configSchema": { "type": "object", "properties": { "cases": { "type": "array" } } },
  "inputs": [ { "name": "in", "dataType": "any" } ],
  "outputs": [ { "name": "else", "dataType": "any" } ],
  "configuredOutputs": "/cases",
  "outputValues": [ { "name": "case", "type": "string" } ],
  "repeatable": true, "requires": []
}
```

This is the `NodeDescriptor` of the moved code, with `kinds`, `typeVersion`, `role`, `provider` and `requires` added. [L01](../low-level-design/L01-contracts.md), section 3, has the type.

| Field | Use |
|---|---|
| `configSchema` | The panel is generated from it. A schema annotation chooses the editor of a field: a model picker, a tool picker, a reference picker, a rule builder, a template editor |
| `inputs`, `outputs`, `configuredOutputs` | The handles drawn on the node. A configured output is a pointer into the node's configuration whose items each add a port |
| `outputValues`, `configuredValues` | What the node produces. The reference picker offers it to later nodes |
| `requires` | Capabilities the node needs: `context`, `sandbox`, `memory`, a named tool. A node whose requirement the deployment lacks is absent from the palette. One whose requirement the workspace lacks is shown disabled, with the reason |
| `provider` | Where it comes from: `studio`, `prism-rag`, or the identifier of an extension package |

The catalogue is assembled by the Catalogue module from four places.

| Source | Contributes | Refreshed |
|---|---|---|
| The node pack, through the descriptors of its `IWorkflowNodeFactory` and `INodeDescriptorSource` types | Every `flow` node, and the fixed nodes of the other kinds | At start-up |
| Extension packages | Their node types | At start-up |
| The context plane: `GET /catalog/{parsers,chunkers,enrichers,compilers,functions,strategies}` of Prism-RAG | The options and schemas of the stage and strategy nodes | Cached for a minute, by the catalogue's own version tag |
| The workspace's catalogue | The tools, MCP servers, skills, guardrails, sandbox profiles and designs that the pickers offer | On change |

A plugin added to Prism-RAG therefore appears on the context canvas without a change to Studio (STU-CTX-10).

## 4. Nodes of an agent canvas

| Type | Port of the agent | Configuration | Becomes in the plan |
|---|---|---|---|
| `agent` (one) | — | Instructions as a template; the model as a route or default, fallbacks, parameters; limits; output as text or fields; how history is compacted | The plan's core |
| `tool` | `tools` | A tool of the catalogue; overrides of its timeout and result limit; whether a call needs approval beyond what policy says | A tool reference |
| `mcp-server` | `tools` | A registered server; which of its tools | A tool-source reference |
| `knowledge` | `context` | A context layer of the solution and a retrieval template; as a provider that retrieves before each answer, as tools the model calls, or both; what to do when retrieval fails | A context binding |
| `memory` | `context` | A memory of a context layer; read, write or both; what is kept for whom | A memory binding |
| `skill` | `skills` | A skill of the catalogue, at a version | A skill reference |
| `guardrail` | `guardrails` | A guardrail of the catalogue; the stage (input, tool call, output); the action on a finding | A guardrail reference |
| `sandbox` (at most one) | `sandbox` | A sandbox profile; whether the agent may run code | A sandbox reference, and the code tool |
| `delegate` | `delegates` | Another agent or team of the solution; a description for the model; whether the conversation travels; whether its failure ends the run | A delegate binding |
| `handoff` | `handoffs` | Another agent of the solution; a description; what history travels | A handoff binding |

`knowledge` and `memory` require the capability `context`. An agent without them is complete.

## 5. A team canvas

`settings.pattern` decides what a connection means and what the validator allows.

| Pattern | Nodes | A connection means | Rules |
|---|---|---|---|
| `supervisor` | One `lead`, `member`s | The lead may delegate to the member | A tree from the lead. A member may itself be a team |
| `handoff` | One `entry`, `member`s | The source may hand the conversation to the target | Any graph. Every member is reachable from the entry |
| `sequential` | `member`s | Order | A single chain |
| `concurrent` | `member`s, one `combine` | Members run together; `combine` merges | `combine` is a rule (concatenate, first, vote) or an agent of the solution |
| `group` | One `manager`, `member`s | Who may speak | `settings.maxTurns`. The manager is a rule (round robin) or an agent |

A `member` names a design of the solution of kind `agent` or `team`. `settings.limits` holds the limits of the whole tree: agents, depth, tokens, cost, time. The validator refuses a cycle between designs: a team may not contain itself through any chain of members and delegates.

## 6. Nodes of a flow canvas

*Moved* nodes are the node pack of Prism-RAG (`PrismRag.Plugins.Nodes` and two tool plugins), with their schemas.

| Category | Type | Does | Origin |
|---|---|---|---|
| Flow | `begin` | Entry. Mode conversational, task or webhook; the input form | Moved |
| | `message` | Sends text to the user, streamed, from a template | Moved |
| | `await-response` | Asks the user and waits | Moved |
| | `approval` | Asks approvers and waits: assignees, how many, expiry, what happens then | New. Was the tool-approval path only |
| | `delay`, `wait-event` | Waits for a time, or for an event of a topic | New |
| | `subflow` | Runs another flow of the solution | New |
| Logic | `switch` | Branches by rules | Moved |
| | `categorize` | Branches by a model's classification | Moved |
| | `loop`, `iteration`, `parallel` | Containers: repeat until a condition, once for each item, branches together | Moved |
| Agents | `agent` | An agent of the solution by name, or an agent set up in the node | Moved, with the reference added |
| | `team` | A team of the solution | Replaces `multi-agent` |
| | `model` | One model call with no tools: a prompt in, text or fields out | New. Was an agent node without tools |
| Context | `retrieval` | Passages from a context layer, by a retrieval template | Moved |
| | `answer` | A cited answer from a context layer | New |
| | `memory-read`, `memory-write` | Searches and writes a memory | Moved |
| Data | `text`, `variable-assigner`, `variable-aggregator`, `data-operations`, `list-operations` | Text, variables, objects and lists | Moved |
| | `document-generator` | A file from content and a template | Moved |
| Actions | `tool` | A tool of the catalogue as a step | Moved |
| | `http-request` | An HTTP call, through the outbound guard | Moved |
| | `code` | A script in a sandbox profile | Moved |

The four nodes of the Context category require the capability `context`, and `code` requires `sandbox`.

Every node may set `onError` in its configuration, as the moved code has it: `retries` (0 to 10), `delayMs` (up to five minutes), and `action`, one of `fail`, `default` (continue with a given output) or `branch` (leave by the node's error port).

## 7. Nodes of a context canvas

| Lane | Type | Configuration | Becomes |
|---|---|---|---|
| Ingestion | `dataset` | An existing dataset or a new one; its embedding model as a default or a route | A dataset, created at publication if new |
| | `source` | Uploads, a connector with its schedule, or URLs | A data source linked to the dataset |
| | `route` | Which documents take this path: media types, a path pattern, metadata | The `match` of an ingestion template |
| | `parse`, `chunk`, `enrich`, `compile`, `embed`, `index` | The plugin and its settings, from Prism-RAG's catalogue | A stage of the template |
| | `extract` | The fields and their types, the target, the skill, the functions that map and validate, the model | An extraction template, named by the ingestion template |
| | `function` | A supporting function, attached to a stage (`apply`) or to an `extract` (`map`, `validate`, `tools`) | A function reference |
| Retrieval | `strategy` | `hybrid`, `graph`, `corrective`, `agentic` or `sql`, with its settings; the datasets it may read | A retrieval template |
| | `answer-settings` | Instructions, model and citation rules for cited answers | Part of the retrieval template |
| | `memory` | A memory: what is extracted from conversations and how long it is kept | A memory and its extraction template |

Rules that keep the canvas within what a template expresses:

- Along one route the stages appear in the order parse, chunk, enrich, extract, compile, embed, index, each at most once. `parse`, `chunk` and `index` are required.
- A route has no branch and no loop. Two kinds of document are two routes, and the last route has no condition.
- An `extract` node's fields are a JSON Schema built in a form. A builder never writes the schema.

The canvas also opens what exists: a context layer made from templates that were written by hand in Prism-RAG is drawn from them, since the mapping of this section runs in both directions.

## 8. References and expressions

| Form | Syntax | Where | Evaluated by |
|---|---|---|---|
| Reference | `{{scope.path}}` | Any value that the schema marks as referable | The node pack, at run time |
| Template | Text with references and filters from a closed list (`upper`, `truncate`, `date`, `json`, `default`, `join`, and the others of the moved renderer) | Instructions, messages, prompts, request bodies | The moved template renderer, a Liquid subset with no includes, no assignments and a bound on output size |
| Rule | A structure, not text: `{ "left": ref, "operator": "contains", "right": value }`, combined with `and` and `or` | `switch`, a loop's condition, `route` | The moved condition evaluator |

| Scope | Holds |
|---|---|
| `sys` | The query, the user, the files of the turn, the history, the turn count, the run and the session |
| `conv` | Conversation variables |
| `env` | Environment entries. A secret entry can be given to a node that accepts a credential, and cannot be put into a template |
| A node's id | That node's outputs, for nodes that come before on every path |
| `loop`, `item` | Inside a container: the loop's variables, the current item and its index |

Operators of a rule: equals, not equal, greater than (or equal), less than (or equal), contains, does not contain, starts with, ends with, is empty, is not empty, in, not in, matches a pattern. The picker offers a reference only where its type fits the operator.

A builder never types a reference: the picker inserts it. A person who knows the syntax may type it, and it is validated the same way.

## 9. Validation

Validation is one function of `Prism.Studio.Canvas`, given a document and a `ValidationContext` (the node catalogue, the solution's designs, the workspace's catalogue and policy). It returns findings, and never throws on a malformed document.

```csharp
public sealed record Finding(
    string Code,               // CNV-nnn, stable
    FindingSeverity Severity,  // Error, Warning, Info
    string? NodeId,
    string Pointer,            // JSON Pointer into the document
    string Message,            // what is wrong, in the reader's language
    string? Fix);              // what to do
```

| Pass | Checks | Codes |
|---|---|---|
| 1. Document | The schema of the document; unique ids; size limits (1,000 nodes, 4,000 edges, nesting 6) | `CNV-1xx` |
| 2. Structure | The shape of its kind (section 2); ports that exist; required connections; single-use nodes; no cycle outside a loop | `CNV-2xx` |
| 3. Configuration | Each node's `config` against its type's schema; a type that the catalogue does not have; a requirement the deployment or workspace lacks | `CNV-3xx` |
| 4. References | Each reference resolves to a scope in reach, on every path, and to a type the place accepts; a secret is used only where a credential is accepted | `CNV-4xx` |
| 5. Solution | Designs, tools, skills, guardrails, sandbox profiles and context layers that are named exist and may be used by the builder; no cycle between designs | `CNV-5xx` |
| 6. Policy | Models that the workspace permits; a tool's risk within its ceiling; MCP servers that are allowed; a sandbox at or above the least isolation; limits within the ceiling | `CNV-6xx` |
| 7. Context | For a context canvas, the compiled templates are sent to Prism-RAG's validation, and its findings are mapped back to nodes | `CNV-7xx` |

| Where it runs | Passes | Purpose |
|---|---|---|
| In the client, as the builder edits | 1 to 4, incrementally, on the changed node and what depends on it | The checklist stays current without a request |
| On the server, on `POST …/draft:validate` and before a test run | 1 to 7 | The authoritative checklist |
| At publication | 1 to 7, again, inside the publication | Nothing published was checked against an older catalogue or policy |

Passes 6 and 7 give warnings on a draft and errors at publication: a builder may draw with a tool that an administrator has yet to allow, and cannot publish until it is.

The client implements passes 1 to 4 a second time, in TypeScript, under the same codes. What is generated from the canvas library is the rule catalogue: the codes, severities and message keys. A golden-file test runs both implementations against the same documents and requires equal findings.

## 10. Upgrading documents

| From | To | What the upgrade does |
|---|---|---|
| `1.0`, kind `agent` | `2.0`, kind `flow` | Renames the kind. A `multi-agent` node becomes a `team` node with a team design created beside it. Adds empty `settings` |
| `1.0`, kind `pipeline` | `2.0`, kind `context` | Renames the kind. `parser` becomes `parse`; `chunker.token` and `chunker.title` become `chunk` with the chunker in its configuration; `transformer` becomes `enrich`; `compiler` becomes `compile`; `indexer` becomes `embed` and `index` |

An upgrade is a pure function in the canvas library, with a fixture for each node type of the moved code. A published version is never upgraded in place: its artefact was built from its own document, and stays.
