# 04 — Compilation and Publishing

How a design becomes artefacts, what an artefact holds, and what happens in a publication. The compilers are in `Prism.Studio.Canvas` and do no I/O. The publication is in the Publishing module.

## 1. The pipeline

```mermaid
flowchart LR
    A[Draft document] --> B[Validate\npasses 1 to 7]
    B --> C[Resolve\nreferences to pins]
    C --> D[Compile\nby kind]
    D --> E{Kind}
    E -->|agent, team, flow| F[Plans]
    E -->|context| G[Templates]
    F --> H[Publication transaction]
    G --> I[Store in Prism-RAG] --> H
    H --> J[(design_versions\npublished_artefacts\noutbox)]
```

*Figure 1. From a draft to a version.*

```csharp
public interface IDesignCompiler
{
    DesignKind Kind { get; }
    CompilationResult Compile(CanvasDocument document, ResolvedReferences references, CompilationOptions options);
}

public sealed record CompilationResult(
    IReadOnlyList<Artefact> Artefacts,           // plans, for the store
    IReadOnlyList<ContextDocument> Context,      // templates and skills, for Prism-RAG
    IReadOnlyList<Finding> Findings);
```

A compiler is a pure function: the same document and the same resolved references give byte-identical artefacts, on any machine and in any Studio version that writes the same plan version. A test holds this for every fixture.

`ResolvedReferences` is what the Publishing module looked up before calling the compiler: each referenced design with its version and artefact, each catalogue item with its registration and hash, each context layer with its binding. The compiler never looks anything up.

## 2. The agent plan

What a design of kind `agent`, an inline agent of a flow, and a member of a team compile to. It is JSON, owned by Studio, and holds no live object.

```json
{
  "plan": "prism.studio/agent/1",
  "name": "support--triage-agent",
  "description": "Routes a support request.",
  "instructions": "You are the first contact for {{env.product}} …",
  "model": {
    "target": "route:assistants",
    "fallbacks": ["anthropic/claude-sonnet-5-6"],
    "parameters": { "temperature": 0.2, "maxOutputTokens": 4096 }
  },
  "limits": { "maxSteps": 25, "maxTokens": 200000, "maxCost": null, "maxActiveMinutes": 10, "maxDepth": 3, "maxAgents": 8 },
  "tools": [
    { "ref": "crm-lookup", "hash": "c0a7…", "source": { "kind": "http", "request": { "method": "GET", "url": "https://crm.example/api/customers/{id}" } },
      "descriptor": { "name": "crm_lookup", "description": "…", "parameterSchema": { }, "risk": "ReadOnly", "timeoutSeconds": 20, "maxResultBytes": 65536 },
      "credential": "crm-api", "approval": "policy" }
  ],
  "mcp": [ { "server": "jira", "tools": ["search_issues"], "pinnedToolsHash": "51be…" } ],
  "context": [
    { "kind": "knowledge", "binding": "main", "retrieval": "support-kb@5", "mode": "provider", "onFailure": "continue" },
    { "kind": "memory", "binding": "main", "memory": "customers", "access": "read-write" }
  ],
  "skills": [ { "name": "refund-policy", "version": "3b1e…" } ],
  "guardrails": [ { "id": "pii.mask", "hash": "7d55…", "stage": "output", "settings": { "kinds": ["email", "phone"] }, "onFinding": "change" } ],
  "sandbox": { "profile": "python-default", "hash": "e19a…", "isolation": "UserSpaceKernel", "codeExecution": true },
  "output": { "mode": "schema", "name": "triage", "schema": { "type": "object", "properties": { "queue": { "type": "string" } } } },
  "delegates": [ { "agent": "support--billing-agent", "version": "9f2c…", "description": "…", "risk": "StateChanging", "passConversation": false, "failureEndsRun": false } ],
  "handoffs": [],
  "handoffHistory": "DropHandoffCalls",
  "compaction": { "strategy": "summarise", "keepTurns": 12 }
}
```

| Part | Rule |
|---|---|
| `plan` | The plan's schema version. The runtime pack chooses its builder by it (section 7) |
| `name` | `<solution>--<design>`, or `<solution>--<flow>--<node>` cut with a hash for an inline agent |
| `model.target` | A route or a default by name, or `connection/model`. A route is not expanded: the workspace may change what it means |
| `tools[].descriptor`, `.source` | A copy of the registration at publication, with its hash. A later edit of the catalogue does not reach this version |
| `tools[].credential`, any secret | A name. Never a value |
| `tools[].approval` | `policy` (what the workspace's approval policy says for the tool's risk) or `always`. A design can ask for more approval, never for less |
| `delegates[].risk` | Set by the compiler from the delegate's own tools: the highest risk among them. Prism-Agents cannot derive it for an agent that a source supplies (STU-DEP-6) |
| `delegates[].agent`, `handoffs[].agent` | A pinned name: the target's plan, stored again under a name that holds its version, because the bindings of Prism-Agents carry a name and no version ([L05](../low-level-design/L05-runtime-pack.md), section 3.3) |
| `delegates[].version` | The delegate's artefact version |
| The artefact's version | The SHA-256 of the workspace's identifier and the canonical plan. Two publications in a workspace that change nothing give the same version, and the second stores nothing. The workspace is in the hash because Prism-Agents records versions by name and version without the tenant (STU-DEP-5): the same solution imported into two workspaces must not meet there under one version |

## 3. The flow plan

What a design of kind `flow`, and a team whose pattern is sequential, concurrent or group, compile to.

```json
{
  "plan": "prism.studio/flow/1",
  "name": "support--intake",
  "version": "7.0.0",
  "limits": { "maxSteps": 200, "maxMinutes": 30, "maxCost": 5.0 },
  "variables": { "conversation": [ { "key": "ticket", "type": "object" } ], "environment": [ { "key": "crmKey", "secret": true, "credential": "crm-api" } ] },
  "nodes": [
    { "id": "begin", "type": "begin", "typeVersion": "1", "config": { "mode": "conversational" } },
    { "id": "triage", "type": "agent", "typeVersion": "1",
      "config": { "agent": "support--triage-agent", "agentVersion": "a41d…", "input": "{{sys.query}}",
                  "onError": { "retries": 1, "delayMs": 500, "action": "branch" } } },
    { "id": "refund-ok", "type": "approval", "typeVersion": "1",
      "config": { "assignTo": ["group:finance"], "requireApprovers": 1, "expiresAfter": "PT24H", "onExpiry": "reject", "onRejection": "returnToNode" } }
  ],
  "edges": [ { "from": "begin", "to": "triage" } ],
  "containers": { }
}
```

| Part | Rule |
|---|---|
| `nodes[].typeVersion` | The version of the node type the document was validated against. The node pack keeps an executor for every type version a supported plan may name |
| `nodes[].config` | Resolved: a design named by slug becomes an artefact name and version; a tool becomes its registration; a sandbox profile becomes its settings |
| `containers` | The body of each `loop`, `iteration` and `parallel`, as nested node and edge lists |
| `version` | `n.0.0`, from the design version's number: the semantic version Prism AI Workflow asks for |
| What is absent | Layout, names, descriptions, and anything of the draft that does not decide behaviour |

| A team's pattern | Compiles to |
|---|---|
| `supervisor` | The lead's agent plan, with a delegate for each member. No flow plan |
| `handoff` | The entry's agent plan and each member's, each with its handoffs. No flow plan |
| `sequential` | A flow plan: `begin`, then one `agent` node for each member in order, each given the result of the one before |
| `concurrent` | A flow plan: `begin`, a `parallel` container with one `agent` node for each member, then the combine rule as a `data-operations` node or the combining agent |
| `group` | A flow plan: a `loop` container bounded by `maxTurns`, in which a manager step chooses the next member and that member's `agent` node runs on the shared transcript |

A team is durable in the last three patterns because it is a workflow. In the first two it is as durable as the agent run that holds it, which Prism-Agents runs on Prism AI Workflow.

## 4. The context plan

A design of kind `context` compiles to documents for Prism-RAG, not to an artefact of Studio's store.

| From the canvas | Document | Identity |
|---|---|---|
| Each route with its stages | An ingestion template | Its name and the hash of its canonical form |
| Each `extract` node | An extraction template | The same |
| Each `compile` node | A compilation template | The same |
| Each `strategy` with the `answer-settings` | A retrieval template | The same |
| Each skill an `extract` names | The skill's folder at the pinned version | Its content hash |
| The `dataset`, `source` and `memory` nodes | Requests that create or update them | Their own identifiers |

The compiler writes templates in the form of Prism-RAG's change document, section 5. What Studio keeps is the list: which templates and skills this version stored, with their identities, in `design_versions.pins`.

## 5. Resolution

Before compilation, every reference of the document is pinned.

| Reference | Resolves to | Fails publication when |
|---|---|---|
| A design of the solution | Its latest published version, or the one being published in the same release | It has no published version and is not in the release |
| A skill, a prompt | The version the node names, or the latest | It was deleted |
| A tool, a guardrail, a sandbox profile | Its current registration and that registration's hash | The builder may not use it, or policy forbids it |
| An MCP server | Its registration and the hash of its current tool list | The server's tool list changed since an administrator last accepted it |
| A model route or default | Its name, after a check that the workspace's settings define it | The workspace has no such route |
| A context layer | Its binding, and the identities its own published version stored | It has no published version, or Prism-RAG is not reachable |
| A secret | Its name, after a check that it exists | It does not exist |

## 6. The publication

```csharp
public sealed record PublishCommand(
    DesignId Design, string DraftHash, string? Notes,
    ReleaseId? Release, PublicationMode Mode);   // Publish, or Test

public sealed record PublishResult(DesignVersionId Version, int Number, IReadOnlyList<ArtefactRef> Artefacts);
```

| Step | Does | On failure |
|---|---|---|
| 1 | Reads the draft. Refuses when its hash is not `DraftHash` | `studio.design.draft_changed` |
| 2 | Validates, passes 1 to 7, against the catalogue and policy as they are now | `studio.design.invalid`, with the findings |
| 3 | Resolves references (section 5) | `studio.publish.unresolved`, naming the reference |
| 4 | Compiles | A finding of the compiler |
| 5 | For a context layer: asks Prism-RAG to validate the templates, then stores the skills and templates as published versions. Storing is idempotent, since an identity is a content hash | `studio.context.rejected`, with Prism-RAG's findings. Nothing of Studio's is written |
| 6 | In one transaction: inserts the `design_versions` row with its pins and the policy version it was checked against; inserts each `published_artefacts` row that does not exist; advances the design's latest version; writes the outbox event `studio.design.published` and the audit record | The transaction rolls back. Templates stored in step 5 stay in Prism-RAG unpinned, where nothing uses them |
| 7 | Answers with the version | — |

A release (STU-SOL-8) runs steps 1 to 5 for each of its designs, in the order of their references, and step 6 once for all of them.

**Publishing is not going live.** A version exists after step 6 and nothing uses it yet.

| Kind of design | Goes live when | Rolled back by |
|---|---|---|
| Agent, team, flow | An app's live version is set to it ([document 06](06-apps-and-delivery.md)), or another design that pins it goes live | Setting the app's live version back |
| Context layer | It is activated: Studio pins its ingestion templates on the datasets and marks its retrieval templates current | Activating an earlier version |

Activating a context layer asks one question first, because it can cost model calls: whether the new templates apply to documents that arrive from now on, or to the documents already there as well. For the second, Studio shows how many documents and Prism-RAG's estimate before it starts the re-ingestion.

An agent that uses a context layer pins a retrieval template by identity. Activating a newer retrieval template does not change a published agent. The agent picks it up when it is published again, which a release does for every design that names the layer.

## 7. Compatibility of artefacts

An artefact outlives the Studio version that wrote it. Three rules keep an old version running after an upgrade.

| Rule | How |
|---|---|
| A plan names its schema version | `prism.studio/agent/1`, `prism.studio/flow/1`. A change that an old builder would misread is a new major number |
| The runtime pack keeps a builder for every plan version it supports | A pack of Studio *n* supports the plan versions of *n* and of the two minor releases before it. Removing a builder is announced one release ahead, with a command that lists the live versions that still need it |
| A node type is versioned | A node executor that changes behaviour is a new type version beside the old one. A plan names the type version it was validated against |

A runtime pack that meets a plan it cannot build answers the component with an exception that says so, which the component treats as "try later", and never with a definition built on a guess.

## 8. Test publications

A test run of a draft (STU-TST-1) uses the same path with `Mode = Test`.

| Difference | Design |
|---|---|
| No version row | Steps 1 to 5 run; step 6 inserts only artefacts, with `test_expires_at` an hour ahead |
| Version | An agent plan's hash as always. A flow plan's version is `0.0.0-test.<document hash>`, a pre-release semantic version, so that a test can never be taken for a published version |
| Validation | Passes 6 and 7 are warnings, not errors, unless the workspace's policy says that tests obey policy too, which is the default |
| Context | A context layer under test is not stored in Prism-RAG. Its templates are sent with the test request to Prism-RAG's template test, on a sample document |
| References | A referenced design is used at its published version, or at its own draft when the builder ticks "with my other drafts", in which case it is test-published as well |
| Clean-up | A leased job deletes test artefacts after they expire. A run that still refers to one finished long before |

## 9. When policy changes

A version records the policy version it was checked against. When an administrator narrows the policy, Studio runs pass 6 over every live version of the workspace before the change is saved, and shows which would no longer pass.

The administrator can save anyway. The components then enforce the new policy at run time: Prism-Agents refuses a tool above the tenant's risk ceiling, and Prism Gateway a model the tenant is not permitted. Studio marks those apps as affected, so that a refusal at run time is explained where the builder looks.

## 10. Export and import

| Topic | Design |
|---|---|
| The package | One archive: `manifest.json` (Studio version, plan versions, what it requires: capabilities, routes, secret names), the designs' documents, the catalogue items they use (tools, MCP registrations without header values, skills with their files, prompts, guardrail choices, sandbox profiles), and for a context layer its templates |
| What is never in it | Secret values, users, sessions, runs, datasets' content |
| Import | Validates the manifest against the target deployment and workspace. For each requirement that is missing it asks for a mapping: this route for that one, this secret, this context binding. It reports what it could not map, and imports drafts, never versions: the target publishes under its own policy |
| The command line | `prism-studio solution export`, `import`, `validate`, `publish`, for a delivery pipeline that moves a solution from one deployment to the next |
| A flow as a workflow document | `prism-studio flow export --format prism-workflow` writes a `*.workflow.json` for a flow that uses only what that format expresses, and lists the nodes that prevent it otherwise (STU-FLW-9) |
