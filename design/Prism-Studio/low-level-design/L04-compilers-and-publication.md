# L04 — Compilers and Publication

How each kind of design is turned into plans, step by step, and what the publication does in the database. The compilers are in `Prism.Studio.Canvas` and are pure. The publication is the Publishing module.

## 1. Inputs to a compiler

```csharp
public interface IDesignCompiler
{
    CanvasKind Kind { get; }
    CompilationResult Compile(CompilationInput input);
}

public sealed record CompilationInput
{
    public required WorkspaceId Workspace { get; init; }
    public required string SolutionSlug { get; init; }
    public required string DesignSlug { get; init; }
    public required CanvasDocument Document { get; init; }
    public required string DocumentHash { get; init; }
    public required ResolvedReferences References { get; init; }
    public required NodeCatalogue Nodes { get; init; }
    public required PublicationMode Mode { get; init; }           // Publish or Test
    public int? VersionNumber { get; init; }                      // the number this publication will get; null for a test
}

public sealed record ResolvedReferences
{
    public IReadOnlyDictionary<string, ResolvedDesign> Designs { get; init; }      // by slug
    public IReadOnlyDictionary<string, ToolPlan> Tools { get; init; }
    public IReadOnlyDictionary<string, ResolvedMcpServer> McpServers { get; init; }
    public IReadOnlyDictionary<string, SkillPlan> Skills { get; init; }
    public IReadOnlyDictionary<string, ResolvedPrompt> Prompts { get; init; }
    public IReadOnlyDictionary<string, GuardrailPlan> Guardrails { get; init; }
    public IReadOnlyList<GuardrailPlan> RequiredGuardrails { get; init; } = [];
    public IReadOnlyDictionary<string, SandboxPlan> Sandboxes { get; init; }
    public IReadOnlyDictionary<string, ResolvedContextLayer> ContextLayers { get; init; }
}

public sealed record ResolvedDesign(string Slug, CanvasKind Kind, int Version)
{
    public required IReadOnlyList<ArtefactRef> Artefacts { get; init; }  // what it compiled to; the first is its entry
    public AgentPlan? AgentPlan { get; init; }                           // for an agent, so that a delegate's risk can be derived
    public string? Description { get; init; }
}
```

A compiler reads nothing else. A reference that `References` does not hold is a defect of the resolver, and the compiler throws `InvalidOperationException` for it. It is not a finding.

## 2. Names

```csharp
public static class ArtefactNames
{
    public static string For(string solution, string design) => $"{solution}--{design}";                 // at most 24 + 2 + 36 = 62
    public static string Inline(string solution, string design, string nodeId)
    {
        var tail = Canonical.Hash(JsonValue.Create(nodeId))[..8];
        var head = For(solution, design);
        return head.Length <= 54 ? $"{head}-{tail}" : $"{head[..54]}-{tail}";                               // at most 63
    }
    public static string Pinned(string name, string version) =>                                           // a delegate or handoff target
        $"{(name.Length <= 50 ? name : name[..50])}-p{version[..12]}";                                     // at most 64
}
```

A name is at most 64 characters, lower-case letters, digits and hyphens, and starts with a letter. That fits what Prism-Agents allows for an agent's name and the pattern Prism AI Workflow asks of a workflow's name. Slugs never hold two hyphens in a row, so a name is read back to its parts without ambiguity.

## 3. The agent compiler

Input: a document of kind `agent`. Output: one agent plan.

| Step | Does |
|---|---|
| 1 | `hub` = the node of type `agent`. Its `config` gives instructions, model, parameters, limits, output, compaction and output release |
| 2 | Where the instructions name a prompt of the catalogue (`config.prompt`), the prompt's text at its pinned version is placed before the node's own instructions, with a blank line between |
| 3 | For each attachment, in the order of node ids, by the table below |
| 4 | Appends each of `RequiredGuardrails` that the agent does not already have with the same id and stage |
| 5 | Orders `tools`, `mcp`, `skills`, `guardrails`, `delegates` and `handoffs` by their key (`ref`, `server`, `name`, `id` then `stage`, `agent`), so that the plan does not depend on drawing order |
| 6 | Checks what only the whole plan shows: the names the model will see are unique (`CNV-505`); a skill with scripts has a sandbox (`CNV-507`) |
| 7 | Returns the plan, with `name` = `ArtefactNames.For(solution, design)` |

| Attachment | Plan element | Detail |
|---|---|---|
| `tool` | `tools[]` | `References.Tools[slug]`, with the node's overrides applied: `timeoutSeconds` and `maxResultBytes` may only be lowered; `approval` may be raised to `always`; `credential` replaces the tool's default |
| `mcp-server` | `mcp[]` | The server's slug, the tools the node selects (all the accepted ones when none is selected), and `PinnedToolsHash` = the server's accepted hash |
| `knowledge` | `context[]`, kind `knowledge` | The layer's binding, the retrieval template's pinned identity, the layer's datasets, `mode`, `onFailure` |
| `memory` | `context[]`, kind `memory` | The binding, the memory's name, `access` |
| `skill` | `skills[]` | Name and pinned version |
| `guardrail` | `guardrails[]` | `References.Guardrails[slug]`, with `stage` and `onFinding` from the node where it sets them |
| `sandbox` | `sandbox` | `References.Sandboxes[slug]`, with `codeExecution` from the node |
| `delegate` | `delegates[]` | The target's entry artefact, under its pinned name (below); `description` from the node, or the target design's; `risk` by section 3.1 |
| `handoff` | `handoffs[]` | The target's entry artefact, under its pinned name, and its description |

**Pinned names.** A binding of Prism-Agents names its target and carries no version. So that a parent always runs the target it was published with, the compiler emits the target's plan a second time as an artefact of the parent's version, under `ArtefactNames.Pinned(target name, target version)`, and the parent's plan names that. The runtime's source resolves a pinned name without a version to the one artefact stored under it (L05, section 3.3). The copy differs from the target's own plan only in its `name`.

A `delegate` or `handoff` whose target is a team is allowed when the team compiled to an agent (patterns `supervisor` and `handoff`). A team that compiled to a workflow cannot be a delegate of an agent: it is a step of a flow. That is finding `CNV-501`, with the fix "use this team in a flow".

### 3.1 A delegate's risk

Prism-Agents derives a delegate's risk from the delegate's tools when the delegate was registered at start-up, and cannot for one that a source supplies. The compiler computes it.

```
Risk(plan):                                             // memoised by artefact version
    r = ReadOnly
    for t in plan.tools:           r = max(r, t.descriptor.risk)
    for m in plan.mcp:             r = max(r, the highest risk among the server's selected tools)
    if plan.sandbox?.codeExecution r = max(r, StateChanging)
    for c in plan.context where c.kind == "memory" and c.access != "read":  r = max(r, StateChanging)
    for d in plan.delegates:       r = max(r, d.risk)   // already computed when d was compiled
    for h in plan.handoffs:        r = max(r, Risk(plan of h))
    return r
```

The order is `ReadOnly` < `StateChanging` < `Destructive`. A cycle cannot occur: validation rule `CNV-502` refuses one before compilation.

## 4. The team compiler

Input: a document of kind `team`. Output depends on `settings.pattern`.

**`supervisor`.** The lead member's agent plan is taken from `References.Designs`, copied, and given one delegate for each member connected from it. The copy is a new plan under the team's name (`ArtefactNames.For(solution, team)`), so that the agent design itself is unchanged and can be used alone. A member that is itself a supervisor team is delegated to by its own entry artefact. The team's `settings.limits` replace the lead's `limits` where they are lower: `maxAgents` and `maxDepth` come from the team.

**`handoff`.** For each member, a copy of its plan under the name `ArtefactNames.Inline(solution, team, member node id)`, with `handoffs` = the members it is connected to. The entry's copy takes the team's name. `handoffHistory` comes from `settings.history`, `DropHandoffCalls` by default. All copies are artefacts of the team's version.

**`sequential`.** A flow plan:

```
begin(mode = task or conversational, as the team is used)
  -> agent(member 1; input = {{sys.query}})
  -> agent(member 2; input = {{member-1.output}})
  -> …
  -> the result is the last member's output
```

**`concurrent`.** A flow plan: `begin`, a `parallel` container with one branch for each member (`agent`, input `{{sys.query}}`), then the combine step:

| `settings.combine` | Node |
|---|---|
| `concatenate` | `text`, joining the members' outputs under their names |
| `first` | `variable-aggregator`, taking the first branch that completed without error |
| `vote` | `list-operations`, the most frequent output; ties go to the first member |
| An agent's slug | `agent`, whose input is a template that lists each member's output |

**`group`.** A flow plan:

```
begin
  -> variable-assigner(conv.transcript = [the task], conv.turn = 0)
  -> loop(until conv.done or conv.turn >= maxTurns)
       body:
         next   = manager step
         switch on next.speaker -> one agent node for each member, input = the transcript as a template
         variable-assigner(conv.transcript += the speaker's output; conv.turn += 1; conv.done = next.done)
  -> message or result: the last output
```

The manager step is a `categorize` node when the manager is a rule (`round-robin` is a `data-operations` node on `conv.turn` instead), and an `agent` node with a structured output `{ speaker, done }` when the manager is an agent of the solution.

In the last three patterns the members' agent plans are referred to by artefact, not copied. The team's own artefact is the workflow.

## 5. The flow compiler

Input: a document of kind `flow`. Output: one flow plan, and one agent plan for each inline agent.

| Step | Does |
|---|---|
| 1 | Removes nodes that `begin` cannot reach (they were a warning, `CNV-206`) |
| 2 | Reads the mode from `begin.config.mode` |
| 3 | For each node, in canonical order, resolves its configuration by the table below, and records what it needs in `FlowPlanNode.References` |
| 4 | For each inline `agent` node, runs the agent compiler on a synthetic agent document made from the node's configuration, under the name `ArtefactNames.Inline(solution, flow, node id)`, and replaces the node's configuration with a reference to that artefact |
| 5 | Sets each node's `TypeVersion` from the catalogue |
| 6 | Copies `onError` as it is, inside `config`: the executor base reads it there |
| 7 | Recurses into each `body` |
| 8 | Sets `version` = `<number>.0.0`, or `0.0.0-test.<first 16 of the document hash>` for a test |

| Node type | Resolution |
|---|---|
| `agent`, by reference | `config.design` (a slug) becomes `config.agent` and `config.agentVersion`, the entry artefact of the design |
| `team` | The team's entry artefact. If it is an agent, the node becomes an `agent` node; if a workflow, a `subflow` node |
| `subflow` | `config.flow` becomes the workflow artefact's name and version |
| `tool` | `config.tool` becomes an inline `ToolPlan` |
| `code` | `config.sandbox` becomes an inline `SandboxPlan` |
| `retrieval`, `answer` | `config.layer` becomes the binding, and `config.retrieval` the pinned template identity |
| `memory-read`, `memory-write` | The binding and the memory's name |
| `model`, `categorize` | The model target is kept as written: a route stays a route |
| `http-request` | A credential's name stays a name |
| Every other type | Unchanged |

A flow's version number is in its plan, so a flow plan differs from one publication to the next even when the document does not. An unchanged document is therefore not published again: section 7, step 2.

## 6. The context compiler

Input: a document of kind `context`. Output: a `ContextPlan`. Templates are written in the form of Prism-RAG's change document, section 5.

| From | Produces |
|---|---|
| Each `dataset` node | A `DatasetRequest`: create with the node's name and embedding model, or use the existing dataset it names |
| Each `source` node | A `SourceRequest`: the connector, its settings, its schedule, linked to its dataset |
| Each `route`, with the stage nodes after it | One ingestion template named `<design>-<route node id>`: `match` from the route's rule (media types, path pattern, metadata conditions); `stages` from the stage nodes' configurations; `apply` from `function` nodes attached to a stage |
| Each `extract` node | One extraction template named `<design>-<node id>`: `scope`, `output.target`, `output.schema` built from the node's field list, `skill` at its pinned version, `map`, `tools` and `validate` from attached `function` nodes, `onInvalid`, `model`. The ingestion template's `extract` stage lists it |
| Each `compile` node | One compilation template: the compilers and their settings |
| Each `strategy` node, with `answer-settings` | One retrieval template named `<design>-<node id>`, or by the node's own `config.name` where the builder gave one, since agents refer to it |
| Each `memory` node | A `MemoryRequest`, and its extraction template where the node replaces the built-in one |
| Each skill named | A `SkillPackage`: the files of the pinned version, from Studio's store |
| The routes of a dataset, in order | A `DatasetPin`: the ordered list of that dataset's ingestion templates |

A field list becomes a JSON Schema by one function: each field has a name, a type (`text`, `number`, `date`, `boolean`, `choice`, `list of …`, `group`), whether it is required, a description that the model reads, and for a choice its allowed values. A builder never sees the schema.

The same mapping runs backwards in `ContextCanvasImporter`, which draws a canvas from templates that exist in Prism-RAG. It is total over what a template can express, because the canvas can express nothing more.

## 7. The publication

```csharp
public sealed record PublishCommand(DesignId Design, string DraftHash, string? Notes, ReleaseId? Release, PublicationMode Mode, string? IdempotencyKey);

public sealed record PublishResult
{
    public DesignVersionId? Version { get; init; }               // null for a test
    public int? Number { get; init; }
    public bool Unchanged { get; init; }                         // the draft equals the latest version
    public required IReadOnlyList<ArtefactRef> Artefacts { get; init; }
    public required ArtefactRef Entry { get; init; }             // what to run
    public IReadOnlyList<Finding> Warnings { get; init; } = [];
}
```

| Step | Does | On failure |
|---|---|---|
| 1 | Authorises: the caller may publish this design | `studio.auth.forbidden` |
| 2 | Reads the draft. Compares its hash with `DraftHash`. If the draft's hash and resolved pins equal those of the latest version, answers with that version and `Unchanged` | `studio.design.draft_changed`, with the current hash |
| 3 | Builds the `ValidationContext`: the node catalogue, the solution index, the catalogue index, the effective policy, the capabilities. Reads `workspace_policies.version` | — |
| 4 | Validates, passes 1 to 6, at the stage of the mode | `studio.design.invalid`, with the findings |
| 5 | Resolves references (section 8) | `studio.publish.unresolved` |
| 6 | Compiles | `studio.design.invalid`, with the compiler's findings |
| 7 | Context only: pass 7 through the context plane; then `PublishAsync`, which stores skills and templates and returns their identities | `studio.context.rejected`; `studio.context.unavailable` (retryable) |
| 8 | The transaction below | Rolled back; `studio.publish.conflict` (retryable) on a serialisation failure |
| 9 | After commit: the outbox delivers `studio.design.published`; the audit outbox delivers the record | Both are retried until delivered |

```sql
BEGIN;
SET LOCAL prism.tenant_id = $workspace;

SELECT latest_version FROM designs WHERE id = $design AND deleted_at IS NULL FOR UPDATE;    -- serialises publications of one design
SELECT document_hash, revision FROM drafts WHERE design_id = $design;                       -- must still equal $draftHash, else abort

INSERT INTO design_versions (id, workspace_id, design_id, number, document, document_hash, notes, pins, artefacts,
                             policy_version, studio_version, release_id, published_by, published_at)
VALUES ($id, $workspace, $design, $latest + 1, …);

INSERT INTO published_artefacts (workspace_id, kind, name, version, schema, content, content_hash, design_version_id, published_at)
VALUES … ON CONFLICT (workspace_id, kind, name, version) DO NOTHING
RETURNING name;                                                                             -- one statement for all artefacts

-- for each artefact that was not returned: it existed. Its stored hash must equal the new one.
SELECT name, content_hash FROM published_artefacts WHERE (workspace_id, kind, name, version) IN (…);
-- a different hash is a defect, never a race: an agent's version is its hash, and a workflow's version is the number
-- this transaction holds the lock for. The transaction is aborted with studio.publish.artefact_collision.

UPDATE designs SET latest_version = $latest + 1, updated_at = $now WHERE id = $design;
INSERT INTO outbox_messages (…) VALUES ('studio.design.published', …);
INSERT INTO audit_outbox (workspace_id, entry, created_at) VALUES ($workspace, $entry, $now);
COMMIT;
```

| Topic | Design |
|---|---|
| Isolation | Read committed, with the row lock on `designs`. Two publications of one design run one after the other, and the second finds a draft hash that no longer matches if the first changed nothing it depends on, or publishes the next number |
| Idempotency | A request with an `Idempotency-Key` that was seen returns the stored result. Without one, step 2's comparison makes a repeated publication of an unchanged draft answer with the same version |
| Size | A transaction inserts one version and at most a few dozen artefacts. A team in the `handoff` pattern with 8 members is 8 artefacts |
| What is outside the transaction | Step 7, the context layer's templates. They are content-addressed in Prism-RAG, so a publication that fails after step 7 leaves templates that nothing pins, and a repeat stores nothing twice |

### 7.1 A release

`POST /solutions/{solution}/releases` with a list of designs.

1. Loads the drafts and builds the reference graph among the listed designs.
2. Orders them so that a design comes after those it refers to (Kahn's algorithm). A cycle was refused by `CNV-502`.
3. Runs steps 1 to 7 for each in that order. A design later in the order resolves an earlier one to the version this release is about to give it, from an in-memory map.
4. Runs step 8 once: one transaction that locks all the listed designs in identifier order (so that two releases cannot deadlock), inserts the `releases` row, then every version and artefact.

If any design fails in step 3, nothing is written.

A design that refers to one that changed but is not listed is published against that design's latest version. The release's answer lists such designs, so that a builder sees that their flow still runs last week's agent.

## 8. Resolution

```csharp
public sealed class ReferenceResolver(IDesignReader designs, ICatalogueReader catalogue, IWorkspaceContext workspace, IEnumerable<IModelPlane> models)
{
    public Task<Result<ResolutionResult>> ResolveAsync(CanvasDocument document, NodeCatalogue nodes, ResolutionScope scope, CancellationToken ct);
}

public sealed record ResolutionResult(ResolvedReferences References, Pins Pins);
public sealed record ResolutionScope(ResolutionMode Mode, string Solution)           // Publish, Release, Test, TestWithDrafts
{
    public IReadOnlyDictionary<string, ResolvedDesign> Release { get; init; }        // the versions a release is about to give
    public Func<string, CancellationToken, Task<Lookup<ResolvedDesign>>>? TestDraft { get; init; }
}
```

It walks every field of the document whose schema has an `x-accepts` annotation (L03, section 2.4), bodies included (`AcceptedValues.Of` in the canvas library), and looks each value up once. `IDesignReader` (Design.Contracts) and `ICatalogueReader` (Catalogue.Contracts) answer a `Lookup<T>`: found, missing, not permitted to the caller, or (a design) unpublished. A refusal is `studio.publish.unresolved` with `details` `kind`, `name` and `reason` for the first name and a field error for each, by pointer; a context layer outranks the rest with `studio.context.not_installed`, then an MCP server's moved list with `studio.mcp.tools_changed`. The policy is not read here: pass 6 of the validator has judged the document already. Until T8.2 to T8.4 the catalogue has no tools, MCP servers or skills, and a document that names one does not resolve.

| Reference | Source | Pinned as |
|---|---|---|
| `design:<kinds>` | `design_versions` at `designs.latest_version`, or the release's map, or for a test "with my other drafts" a test publication of that draft | The version number and its artefacts |
| `catalogue:tool` | `tools` | A `ToolPlan` with the row's descriptor, source and `registration_hash` |
| `catalogue:mcp-server` | `mcp_servers` | The slug and `accepted_tools_hash`. Refused when `tools_hash` differs from it |
| `catalogue:skill` | `skill_versions` at the version named, or `skills.latest_version` | Name and version |
| `catalogue:prompt` | `prompt_versions` | The text |
| `catalogue:guardrail` | `guardrail_choices` | A `GuardrailPlan` with `registration_hash`; and separately every row with `required` |
| `catalogue:sandbox` | `sandbox_profiles` | A `SandboxPlan` with `registration_hash` |
| `catalogue:context` | The context layer design's version at `designs.live_version` | The binding and the identities in that version's `artefacts` |
| `model:<kind>` | The model plane's `ResolveAsync`, to check that it exists | The text as written |
| `credential` | `tool_credentials` or `secrets` | The name |

A test publication resolves a context layer that has no live version to its latest published one, and fails only if it has none.

## 9. Test publications

`Mode = Test` differs in four places.

| Where | Difference |
|---|---|
| Step 2 | No comparison with the latest version: a test always runs the draft |
| Step 4 | The stage is `Test` (L03, section 3.2) |
| Step 7 | Skipped. A context design is not test-published at all: its test is `TestTemplateAsync` on a sample |
| Step 8 | No `design_versions` row, no change to `designs`, no outbox event. Only artefacts, with `test_expires_at = now + 1 hour` and `design_version_id` null |

A workflow's test version is `0.0.0-test.<hash16>`. An agent's version is its hash as always, so a test of an unchanged agent reuses the published artefact, and the insert does nothing. In that case the row keeps its null `test_expires_at` and is never swept.

Sweep, every five minutes under the lease `artefact-sweep`:

```sql
DELETE FROM prism_studio.published_artefacts
 WHERE test_expires_at < now()
   AND NOT EXISTS (SELECT 1 FROM prism_studio.run_links r
                    WHERE r.workspace_id = published_artefacts.workspace_id
                      AND r.artefact_name = published_artefacts.name AND r.artefact_version = published_artefacts.version
                      AND r.final_status IS NULL);
```

A test run that is still waiting for a person keeps its artefact.

## 10. Activation of a context layer

`POST …/designs/{design}:activate` with a version number and `reapply` (`new-documents` or `all-documents`).

1. Reads the version's `artefacts`: the template identities and the dataset pins.
2. For `all-documents`, asks Prism-RAG how many documents each dataset would re-ingest, and returns that as a preview unless the request carries `confirm: true`.
3. Calls `IContextPlane.ActivateAsync(binding, pins, reapply)`. Prism-RAG pins the templates on the datasets, and for `all-documents` starts the re-ingestion as its own operation.
4. `UPDATE designs SET live_version = $n`, with an audit record.

Step 3 before step 4: if step 4 fails, a repeat of the request finds the datasets already pinned and completes. If step 3 fails, nothing changed.

## 11. Failure matrix

| Failure | State afterwards | What the caller does |
|---|---|---|
| The draft changed during publication | Nothing written | Reload and publish again |
| Validation or compilation findings | Nothing written | Fix the draft |
| A referenced design has no version | Nothing written | Publish it first, or use a release |
| Prism-RAG unreachable at step 7 | Nothing written | Retry |
| Prism-RAG stored templates, then the transaction failed | Unpinned templates in Prism-RAG | Retry: the templates are found, the transaction runs |
| The transaction committed and the response was lost | The version exists | Retry with the same idempotency key, or without one: step 2 answers `Unchanged` |
| The outbox event was not delivered | The version exists; subscribers do not know yet | Nothing: the dispatcher retries |
| A runtime host cannot read the new artefact yet | Not possible when it shares the database. With the HTTP reader, the design part must be reachable for the first read of a version | The component treats the exception as "try later" |
