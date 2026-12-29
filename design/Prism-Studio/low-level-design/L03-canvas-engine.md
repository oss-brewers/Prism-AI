# L03 — Canvas Engine

The algorithms of `Prism.Studio.Canvas`: how a document is made canonical and hashed, how references are parsed and checked, the rules of validation with their codes, and how a document of an earlier schema is upgraded. The library does no I/O. Everything it needs from outside arrives in a `ValidationContext`.

## 1. Canonical form and hashing

The same function makes the canonical form of a canvas document, a plan and a catalogue registration. It is in `Prism.Studio.Abstractions` (namespace `Prism.Studio.Canvas` kept), not the canvas library, so that the runtime, which references no canvas, can version plans.

```csharp
public enum CanonicalForm { Plain, CanvasDocument }              // Plain: RFC 8785 alone; CanvasDocument: also the document rules below
public static class Canonical
{
    public static byte[] Bytes(JsonNode? value, CanonicalForm form = CanonicalForm.Plain);   // UTF-8, no byte-order mark, no whitespace
    public static string Text(JsonNode? value, CanonicalForm form = CanonicalForm.Plain);
    public static string Hash(JsonNode? value, CanonicalForm form = CanonicalForm.Plain);    // SHA-256 of Bytes, lower-case hexadecimal, 64 characters
    public static string HashFor(WorkspaceId workspace, JsonNode? value, CanonicalForm form = CanonicalForm.Plain);   // SHA-256 of workspace + 0x00 + Bytes
}
```

The workspace's hash is a method of its own, `HashFor`, because the public-API analyser refuses two overloads with optional parameters. A plan is validated against its embedded JSON Schema by `PlanSchema` in the Abstractions, an interpreter of the keywords those schemas use, since rule 2 of [design 01](../design/01-solution-structure-and-conventions.md) allows the Abstractions no validation package.

| Rule | Detail |
|---|---|
| Objects | Members in ascending order of their names, compared by UTF-16 code unit, as RFC 8785 does. A member whose value is null is left out, so that a missing property and a null one are equal |
| Arrays | In their own order. Three arrays are sorted first, because their order never decides behaviour: `nodes` by `id`; `edges` by `from`, then the port with null as `default`, then `to`; `variables.conversation` and `variables.environment` by `key`. The same applies inside every `body` |
| Numbers | The shortest form that reads back to the same IEEE 754 double, as RFC 8785 specifies. An integer has no fraction and no exponent |
| Strings | Minimal JSON escaping, as RFC 8785 specifies. No normalisation of the text itself: two strings that differ only in Unicode form are different |
| Left out of a document's hash | `layout`, and the extension data whose name starts with `x-ui`, at any depth |
| Members a reader fills in | Left out when they hold the value a reader gives them when absent: an empty `settings`, `variables`, `edges` or `config`, a variable's `type` of `string`, an entry's `secret` of false, an edge's `port` of `default`. A document written back from the typed model then hashes as the document it was read from (T5.1) |
| Kept in it | A node's `name`: it appears in a run's events and in the model's view of a delegate |
| A default | Of a node's configuration schema, is not written in: a property that equals its schema's default is still a property. The compilers, not the canonical form, apply defaults |

Because the compilers iterate nodes and edges in canonical order, two documents with the same hash give the same plans, however their arrays were ordered on the canvas.

`HashFor(workspace, value)` is used for an agent artefact's version only ([design 04](../design/04-compilation-and-publishing.md), section 2).

## 2. References

*Moved*: `ReferenceParser`, `VariableReference`, `ParsedText`, `ReferenceResolver`, `ReferenceValidator`, `TemplateRenderer`, `ConditionEvaluator`.

### 2.1 Grammar

```
text        = { literal | reference } ;
reference   = "{{" ws root { "." name | "[" index "]" } ws [ "|" filter { "|" filter } ] ws "}}" ;
root        = "sys" | "conv" | "env" | "loop" | "item" | nodeId ;
nodeId      = letter { letter | digit | "-" | "_" } ;
name        = ( letter | "_" ) { letter | digit | "_" } ;
index       = digit { digit } ;
filter      = name [ ":" argument { "," argument } ] ;
```

`ReferenceParser.Parse(text)` returns `ParsedText(References, Errors, Whole, IsTemplate)`.

| Result | Meaning |
|---|---|
| `Whole` is set | The text is exactly one reference with no filter. The value keeps its type: a reference to an array yields the array |
| `IsTemplate` | The text mixes literals and references, or uses a filter. The value is a string |
| `Errors` | Each with its position: an unclosed brace, an empty path, an unknown filter |

The node ids `sys`, `conv`, `env`, `loop` and `item` are reserved, so a root is never ambiguous.

### 2.2 Scopes

| Root | Holds | Written by |
|---|---|---|
| `sys` | `query`, `user_id`, `conversation_turns`, `files`, `history` (moved); `run_id`, `session_id`, `app`, `started_at` (new) | The `begin` node, once. `started_at` is the run's start time, never the current time, so that a replayed step reads the same value |
| `conv` | The conversation variables the document declares | `variable-assigner`, and the session between turns |
| `env` | The environment entries. A secret entry resolves only where the consuming field's schema is annotated `x-accepts: credential` | `IEnvironmentVariableSource`, at activation |
| A node id | The outputs of that node: its `OutputValues`, and those its configuration adds (`ConfiguredValues`) | The node, when it completes |
| `loop`, `item` | Inside a container whose descriptor has `BodyScope`: the loop's variables and index, or the current item and its index. A node whose descriptor names a root in the hint `ownScope` gives that root to its own configuration: a context layer's `route`, whose rule reads the document as `item` (`item.mediaType`, `item.path`, `item.metadata.<key>`) | The container; for a route, Prism-RAG, as each document arrives |

At run time the roots are scopes of the workflow state, read and written through `VariableStore` (moved). A value larger than 64 KB is stored as a blob and the state holds its handle.

### 2.3 Is the reference in reach?

A reference from node *N* to node *M* is in reach when *M* has completed on every path by which *N* can be activated. That is dominance.

```
Reach(graph, begin):
    dom = dominators of graph from begin              // Cooper, Harvey and Kennedy's iterative algorithm; O(E · α) in practice
    for each node N, for each reference r in N.config to a node M:
        if M == N                              -> CNV-404 (a node refers to itself)
        else if M not in graph and M in an enclosing graph:
            the container C of this graph must be dominated by M in its own graph, or be M's descendant -> else CNV-403
        else if M is inside a container that does not contain N:
            allowed only for the container's declared outputs, referred to as {{C.name}}             -> else CNV-405
        else if M dominates N                  -> in reach
        else if M can reach N                  -> CNV-402, a warning: "may be empty on some paths"
        else                                   -> CNV-401, an error: "never runs before this node"
```

| Case | Result |
|---|---|
| `M` dominates `N` | In reach |
| `M` is on some paths to `N` only | Warning `CNV-402`. It is not an error because a node after a `switch` legitimately reads what one branch wrote; the missing value is the type's default, by `MissingVariablePolicy.Default`. The node type `variable-aggregator` exists to make this explicit, and its own references never warn |
| `M` cannot reach `N` | Error `CNV-401` |
| A cycle | Only inside a `loop` body, where the graph for this analysis is the body with its back edge removed. A node may read its own previous iteration through `loop.<variable>`, never through its node id |
| `parallel` | Each branch is analysed as its own graph. A branch cannot refer to a node of another branch (`CNV-406`) |
| Entries | The document's graph is entered at `begin`; a body at its one source (a node no edge enters), or its first node when it has none; a body with several sources, as a `parallel`'s, has a branch for each (T5.4) |
| Other kinds | Only a flow's nodes refer to one another. In every kind, `loop` and `item` need a container that provides them, or a node that gives the root to its own configuration (`ownScope`, section 2.2), and a reference to such a root is of type `any` (`CNV-411`) |

### 2.4 Types

| Type | Accepts a value of |
|---|---|
| `any` | Every type |
| `string` | `string`; and `number` and `boolean`, which a template turns into text |
| `number`, `boolean`, `object`, `array`, `file` | The same type only |

The type of `{{M.a.b}}` is found by walking: `M`'s `OutputValues` for `a`; then, when `a` is an object with a known schema (an agent's structured output, an `extract` schema, a tool's declared result), that schema for `b`; otherwise `any`. A path that the schema proves absent is `CNV-407`. A path that cannot be checked is accepted.

Where a field's schema carries `x-accepts`, the reference picker and the validator use it:

| `x-accepts` | The field takes |
|---|---|
| `reference` | A whole reference of the field's type, or a literal |
| `template` | A template |
| `rule` | A rule structure (section 2.5) |
| `credential` | The key of a secret environment entry, or a credential's name |
| `design:<kinds>` | The slug of a design of the solution, of one of the kinds |
| `catalogue:<kind>` | The slug of a catalogue item: `tool`, `mcp-server`, `skill`, `prompt`, `guardrail`, `sandbox`, `context` |
| `model:<kind>` | A model target of that kind |

### 2.5 Rules and templates

A rule is a structure. The canvas never stores a condition as text.

```json
{ "all": [ { "left": "{{triage.queue}}", "operator": "equals", "right": "billing" },
           { "any": [ { "left": "{{sys.files}}", "operator": "is_not_empty" },
                      { "left": "{{conv.priority}}", "operator": "gte", "right": 3 } ] } ] }
```

| Operator | Left type | Right |
|---|---|---|
| `equals`, `not_equals` | Any | Same type |
| `gt`, `gte`, `lt`, `lte` | `number`, or a string that is a date | Same |
| `contains`, `not_contains` | `string` (substring), `array` (member) | `string`, or the member's type |
| `starts_with`, `ends_with`, `matches` | `string` | `string`. A `matches` pattern is compiled with a time limit of 100 ms, and refused at validation if it does not compile |
| `in`, `not_in` | Any | `array` |
| `is_empty`, `is_not_empty` | Any | None |

Nesting is at most 4 deep and a rule has at most 50 leaves. Comparison is ordinal and case-sensitive unless the leaf sets `"ignoreCase": true`.

A template is rendered by the moved renderer: a Liquid subset through Fluid, with tags limited to `if`, `unless`, `for` and `case` (with their parts, and `raw` and `comment`, which render nothing of their own); no `include`, `render`, `assign` or `capture`; the filters of the moved list; at most 10,000 iterations and 256 KB of output. A secret environment entry is never available to a template: its use there is `CNV-408`, and a `TemplateModel` takes the environment only from the document's entries and leaves the secret ones out.

## 3. Validation

```csharp
public sealed class CanvasValidator(IEnumerable<ICanvasRule> rules)
{
    public ValidationReport Validate(CanvasDocument document, ValidationContext context, ValidationPasses passes);
}

public interface ICanvasRule
{
    RuleInfo Info { get; }                                       // Code, Pass, default Severity, Kinds, ClientSide
    void Check(RuleContext context);                             // adds findings
}

public sealed record ValidationContext
{
    public required NodeCatalogue Nodes { get; init; }           // descriptors by type, for the document's kind; for a context layer, as its binding offers them
    public SolutionIndex? Solution { get; init; }                // designs of the solution: slug, kind, has a published version, references
    public CatalogueIndex? Catalogue { get; init; }              // tools, MCP servers, skills, prompts, guardrails, sandboxes, context bindings, secret names
    public IPolicyJudge? Policy { get; init; }                  // the policy in force, answered by PolicyCheck's own rules (PolicyJudge)
    public IReadOnlySet<string> Capabilities { get; init; } = FrozenSet<string>.Empty;
    public IReadOnlySet<string>? WorkspaceCapabilities { get; init; }   // CNV-302: what the workspace may use; a warning in a draft
    public PublicationStage Stage { get; init; }                 // Draft, Test, Publish: decides the severity of passes 6 and 7
    public bool TestsObeyPolicy { get; init; } = true;
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? SupportedTypeVersions { get; init; }   // CNV-306
    public IReadOnlyDictionary<string, Func<CanvasNode, IReadOnlyList<string>>> NodeChecks { get; init; }   // CNV-304, from T7.1
}
```

The canvas library references no module, so the policy reaches it as `IPolicyJudge` (in the Abstractions, beside `Finding`): one question for each rule of pass 6. The Workspaces module's `PolicyJudge` answers each from the rule of `PolicyCheck` that judges a published plan, over a plan that holds only what the question names, so that a draft and its plan are judged by one function (T5.5).

| Property | Rule |
|---|---|
| Never throws | A malformed document gives findings. The only exception is `ArgumentNullException` |
| Deterministic | Findings are ordered by pass, then node id, then pointer, then code |
| Stops early | A pass runs only if no earlier pass gave an error that makes it meaningless: pass 1 errors stop everything; pass 2 errors stop pass 4 |
| Cost | Linear in nodes and edges, except dominators. A document of 1,000 nodes validates in well under the 300 ms of STU-PERF-2 |

### 3.1 Rule catalogue

Pass 1 — Document

| Code | Checks |
|---|---|
| CNV-101 | The document matches the JSON Schema of its schema version |
| CNV-102 | `schemaVersion` is one this library reads |
| CNV-103 | Node ids are unique in the whole document, bodies included, and match the id pattern; none is a reserved root |
| CNV-104 | At most 1,000 nodes, 4,000 edges, nesting of 6, and 2 MB in canonical form |
| CNV-105 | Variable keys are unique in their scope and match the name pattern |
| CNV-106 | A secret environment entry has a `credential` and no `value`; a plain one has no `credential` |
| CNV-107 | `settings` matches the schema of the document's kind |

Pass 2 — Structure

| Code | Kinds | Checks |
|---|---|---|
| CNV-201 | All | Every edge's `from` and `to` exist in the same graph |
| CNV-202 | All | An edge's port is one the source node has, by its descriptor and configuration |
| CNV-203 | All but agent and team | A node's required input is connected. A node of a body with no edge into it is an entry of the body, which takes its input from the container |
| CNV-204 | All | A node type marked not repeatable appears once |
| CNV-205 | Flow | Exactly one `begin`, at the top and never in a body, with no incoming edge |
| CNV-206 | Flow | Every node is reachable from `begin` (a warning: unreachable nodes are not compiled) |
| CNV-207 | Flow | No cycle outside a `loop` body |
| CNV-208 | Flow | A container has a body with at least one node; an `iteration` and a `loop` body has one entry |
| CNV-209 | Flow | A conversational flow has a path that ends in `message` or an agent whose output is shown |
| CNV-210 | Agent | Exactly one node of type `agent` |
| CNV-211 | Agent | Every other node is connected to the agent node, on the port its type belongs to, and to nothing else |
| CNV-212 | Agent | At most one `sandbox` attachment |
| CNV-220 | Team | The nodes and connections fit `settings.pattern` (the table of design 03, section 5) |
| CNV-221 | Team | Every member is reachable from the lead or the entry |
| CNV-230 | Context | No edge joins the ingestion lane and the retrieval lane |
| CNV-231 | Context | Along a route the stages appear in the fixed order, each at most once; `parse`, `chunk` and `index` are present |
| CNV-232 | Context | Exactly one route of a dataset has no condition, and it is the last in the order the compiler tries routes, their node ids |
| CNV-233 | Context | At least one `dataset`; every route starts at one |
| CNV-234 | Context | A route's rule says only what a template's `match` can: the media type equal to one or in a list, the path matching the pattern Prism-RAG makes of a glob, metadata conditions by the operators of Prism-RAG's filter under `all` or one group of `any` (L04, section 6). Each other part is reported where it is |

Pass 3 — Configuration

| Code | Checks |
|---|---|
| CNV-301 | The node's type is in the catalogue for this kind |
| CNV-302 | A capability the type requires is present in the deployment (an error) and in the workspace (an error at publication, a warning in a draft) |
| CNV-303 | `config` matches the type's `ConfigSchema` |
| CNV-304 | The node's own check: `IWorkflowNodeFactory.Validate` |
| CNV-305 | `onError` is well formed: `retries` 0 to 10, `delayMs` up to 300,000, `action` one of `fail`, `default`, `branch`; `branch` only where the node has an `error` port connected; `default` has `defaultOutputs` that match the node's output values |
| CNV-306 | The type version the catalogue offers is one the runtime pack of this deployment supports |

A context layer is validated against the node catalogue of its binding, which `GET /catalog/nodes?binding=<name>` also answers. A node type that names a plugin (a parser, chunker, enricher, compiler, function or strategy) lists the binding's choices in a `oneOf` of their identifiers with no `enum`, so that a plugin the binding lacks is pass 7's finding, not `CNV-303`; a function is listed as `id@version`. Each choice but a function brings its settings as a field of its own, named by the plugin's identifier and shown only while it is chosen: `x-visible-when`, a rule whose `left` is the name of the sibling field that chooses.

Pass 4 — References

| Code | Checks |
|---|---|
| CNV-401 to CNV-407 | Section 2.3 and 2.4. CNV-407 is also a whole reference whose type the field's schema does not take; such a reference is not a string against the field's type (CNV-303) |
| CNV-408 | A secret is used only in a field that accepts a credential |
| CNV-409 | A reference parses; a filter exists; a rule's operator fits its operand types |
| CNV-410 | A `conv` or `env` key is declared; a `sys` key exists |
| CNV-411 | A `loop` or `item` reference is inside a container that provides it, or in the configuration of a node that gives the root to itself (`ownScope`: a route's rule reads `item`). Both validators, the server's and the client's, judge it so |

Pass 5 — Solution

| Code | Checks |
|---|---|
| CNV-501 | A design named in a field that accepts one exists in the solution, is of an accepted kind, and the builder may read it |
| CNV-502 | The designs of the solution form no cycle through this document: a team does not contain itself, an agent does not delegate to itself through others, a flow does not call itself |
| CNV-503 | A catalogue item named exists and the builder may use it |
| CNV-504 | A skill or prompt version named exists |
| CNV-505 | Names the model will see are unique within one agent: tool names, `delegate_to_<agent>` names, MCP tool names |
| CNV-506 | A credential a tool needs is set, and is of a kind the tool accepts |
| CNV-507 | A skill with scripts is attached only to an agent with a sandbox |
| CNV-508 | A secret named exists |
| CNV-509 | At publication only: every design referred to has a published version, or is in the same release |
| CNV-510 | A warning: an agent set up in a flow's node may use more tokens than the whole flow (L05, section 9) |
| CNV-511 | A warning: an app of kind `api` serves the design, and a node of it asks a person (an answer, an approval, a tool that always asks), which a caller of the OpenAI form cannot answer (L07, section 9) |

Pass 6 — Policy (L08, section 4, defines `EffectivePolicy`)

| Code | Checks |
|---|---|
| CNV-601 | A model target is permitted, and a route or default named exists in the workspace's model settings |
| CNV-602 | A tool is allowed, and its risk is at or below the ceiling |
| CNV-603 | An MCP server is registered, enabled, on an allowed host, and its tool list is the accepted one (registration and the tool list are CNV-503's) |
| CNV-604 | A sandbox profile's isolation is at or above the least allowed, and its limits within the widest |
| CNV-605 | Limits are within the ceiling |
| CNV-606 | Every guardrail the workspace requires is present on every agent (an info finding: the compiler adds them) |
| CNV-607 | A context layer may be attached, and its binding is allowed |
| CNV-608 | `http-request` and HTTP tools address only allowed hosts, and no address the outbound guard refuses |

Pass 7 — Context

| Code | Checks |
|---|---|
| CNV-701 | The templates the canvas compiles to pass Prism-RAG's validation. Each of its findings is mapped to the node of the longest template path it came from, or to the document. `TPL-401` (a template naming another of the same layer) and `TPL-402` (one naming a skill of Studio's catalogue) are information, since the publication stores those before the template (L04, section 7) |
| CNV-702 | The datasets a retrieval strategy reads share one embedding model |
| CNV-703 | A retrieval strategy is available in the bound deployment: `agentic` needs Prism-Agents registered there |

Pass 7 is the only one that needs a network call. The Publishing module performs it over the context plane (`IContextLayerCheck`), compiling the layer with the context compiler, and the Design module asks it at a draft's validation as well as at publication, so that what Prism-RAG would refuse is shown while the layer is drawn; the library itself only maps the findings. In a draft, a Prism-RAG that cannot be reached leaves the pass out; at publication it is `studio.context.unavailable`.

### 3.2 Severity by stage

| Pass | Draft | Test | Publish |
|---|---|---|---|
| 1 to 5 | As the rule says | The same | The same |
| 6 | Warnings | Errors, unless the policy sets `testsObeyPolicy` to false | Errors |
| 7 | Warnings, or not run when Prism-RAG cannot be reached | Not run: a context layer under test is tried, not validated | Errors, refused as `studio.context.rejected` (L04, section 7) |

### 3.3 Two implementations, one catalogue

| Part | Server | Client |
|---|---|---|
| The rule catalogue: codes, passes, severities, message and fix keys | `RuleCatalogue` in C# | Generated from it as `rules.generated.ts` at build time |
| Passes 1 to 4 | The rules of section 3.1 | Written again in TypeScript, under the same codes, so that the checklist updates as the builder types |
| Passes 5 to 7 | The rules | Not implemented: the client shows the server's last findings for these, marked with the document hash they were made for |
| Parity | `ValidatorParityTests` | Both run over the golden documents; the findings of passes 1 to 4 must be equal, code for code and pointer for pointer |

## 4. Structural difference

`CanvasDiff.Between(from, to)` gives what the versions panel shows. It is the moved `diffCanvases`, done on the server as well.

| Element | Compared by | Reported as |
|---|---|---|
| Nodes | `id` | Added, removed, or changed: a JSON Patch of `config`, a rename, a change of `type` |
| Edges | (`from`, port, `to`) | Added, removed |
| Variables | Scope and `key` | Added, removed, changed |
| Settings | Pointer | A JSON Patch |
| A body | Recursively, under its container | — |

Layout is not compared.

## 5. Upgrading a document

```csharp
public static class CanvasUpgrade
{
    public static UpgradeResult ToCurrent(JsonNode document, UpgradeContext? context = null);
        // the upgraded document, the steps applied, the pending designs, and what needs the builder's attention;
        // or CNV-102 for a version no step reads. It never throws for a malformed document.
}

public sealed record UpgradeContext { public string? Dataset { get; init; } public string? Binding { get; init; } }   // steps 5 and 6
```

`CanvasReader.Read` upgrades a 1.0 document before it reads it, and the reading carries the `UpgradeResult` (its `FromVersion` is the `upgradedFrom` the API answers). What needs attention is said by key: `upgrade.dataset_unbound`, `upgrade.binding_missing`, `upgrade.team_created` and `upgrade.agent_created`, each with the node and a pointer.

An upgrade is a chain of pure steps, each from one schema version to the next. Only one step exists.

**1.0 to 2.0**

| Step | Does |
|---|---|
| 1 | `schemaVersion` becomes `2.0`; `settings` is added as `{}` |
| 2 | `kind` `agent` becomes `flow`; `pipeline` becomes `context` |
| 3 | Flow: a `multi-agent` node becomes a `team` node. Its inline members cannot stay inline, so the result carries a `PendingDesign` for each: a team design, and an agent design for each member, which the Design module creates in the same solution when it saves the upgraded draft. The team's pattern is the node's `mode` (`sequential`, `concurrent` with a `combine` node, `handoff` with the first member as `entry`); an agent design names the 1.0 agent it stands for in `x-upgraded-from` and needs the builder's instructions |
| 4 | Flow: an `agent` node keeps its inline configuration, which 2.0 still allows |
| 5 | Context: `begin` becomes a `dataset` node bound to the dataset the pipeline was used with, or an unbound one that the checklist flags; `parser` becomes `parse`; `chunker.token` and `chunker.title` become `chunk` with `"chunker": "token"` or `"title"` in its configuration; `transformer` becomes `enrich`; `compiler` becomes `compile`; `indexer` becomes `embed` followed by `index`, with the indexer's embedding settings (`embedding`, `embeddingModel`, `model`, `dimensions`) on the first. No `route` is added: a dataset without routes is one route |
| 6 | Context: `settings.binding` is set to the workspace's only binding, or left for the checklist |
| 7 | Environment entries get `credential` set to their own key where `secret` is true, which is where their value was looked up in 1.0 |

A document is upgraded when it is read from `drafts`, and written back at the next save. A row of `design_versions` is never rewritten: its artefact was built from its own document. The fixtures are the canvases of Prism-RAG's tests, one for each node type, each with its expected 2.0 form.
