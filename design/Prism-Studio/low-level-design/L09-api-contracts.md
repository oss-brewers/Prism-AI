# L09 — API Contracts

The wire shapes of the routes that carry the product: drafts, validation, publication, the catalogue, apps, runs and the inbox; the payload of every event of a run; and the error catalogue. [Design 08](../design/08-api-and-web-client.md) lists every route. The OpenAPI description generated from the code is the full contract; this document fixes the shapes that the web client, the command line and the runtime depend on.

## 1. Conventions on the wire

| Topic | Rule |
|---|---|
| JSON | Camel case. Times as RFC 3339 in UTC. Durations as ISO 8601. Money as a decimal string with a currency beside it |
| A missing value | The property is left out. `null` is sent only where it means "clear this" |
| Identifiers | Strings. A design, an app and a solution may be addressed by identifier or by slug |
| Paging | `?cursor=&limit=` (limit 1 to 200, default 50). The answer: `{ "items": […], "nextCursor": "…" }`; the cursor is opaque and is left out on the last page |
| Concurrency | An entity carries `etag`. An update sends it in `If-Match`; a mismatch is `412` with the current entity |
| Idempotency | `Idempotency-Key` on a `POST` that creates or starts. The stored answer is returned for 24 hours |
| Long work | `202` with `{ "operation": { "id", "state", "progress", "result", "error" } }` and a `Location` |
| Versioning | `/api/v1`. A field is added without notice. A field is removed, renamed or retyped only in a new version |
| Tracing | `traceparent` is accepted and continued. Every answer has `X-Trace-Id` |
| The description | OpenAPI 3.1, pinned since .NET 11 writes 3.2 by default, served at `/openapi/v1.json` and committed as `openapi/v1.json` |

## 2. Design

### 2.1 Drafts

`GET …/designs/{design}/draft`

```json
{
  "designId": "0196…", "kind": "flow", "revision": 41,
  "documentHash": "5d1c…e0",
  "document": { "schemaVersion": "2.0", "kind": "flow", "settings": {}, "variables": {}, "nodes": [], "edges": [], "layout": {} },
  "upgradedFrom": null,
  "lock": { "holder": { "id": "…", "name": "Dana" }, "until": "2026-12-24T10:02:00Z", "mine": true },
  "findings": { "forHash": "5d1c…e0", "items": [] },
  "updatedBy": { "id": "…", "name": "Dana" }, "updatedAt": "2026-12-24T10:00:12Z"
}
```

`PUT …/designs/{design}/draft`

```json
{ "baseHash": "5d1c…e0", "document": { } }
```

| Answer | Body |
|---|---|
| `200` | `{ "revision": 42, "documentHash": "a7…", "updatedAt": "…" }` |
| `409 studio.design.draft_changed` | The problem, with `current`: the draft as `GET` returns it, so that the client can show the difference |
| `413 studio.design.too_large` | — |
| `422 studio.design.unreadable` | The document is not JSON of a schema version this server reads. A document with validation findings is not refused here: a draft may be invalid |

The server computes the hash from the canonical form. It ignores a hash the client sends for the new document.

### 2.2 Validation

`POST …/draft:validate` with `{ "baseHash": "…" }`, or with `{ "document": {…} }` to validate without saving.

```json
{
  "forHash": "a7…",
  "passesRun": [1, 2, 3, 4, 5, 6],
  "counts": { "error": 1, "warning": 2, "info": 0 },
  "findings": [
    { "code": "CNV-402", "severity": "warning", "nodeId": "reply", "pointer": "/nodes/4/config/text",
      "message": "\"Lookup\" may not have run when \"Reply\" starts.", "fix": "Join the branches with a Variable aggregator, or give a default.",
      "relatedNodeId": "lookup", "arguments": { "source": "lookup", "target": "reply" } }
  ]
}
```

`pointer` is a JSON Pointer into the document as it was sent, not into its canonical form, so that the client can focus the field.

### 2.3 Publication

`POST …/designs/{design}:publish`

```json
{ "draftHash": "a7…", "notes": "Adds the refund branch." }
```

`201`

```json
{
  "version": { "id": "0196…", "number": 8, "documentHash": "a7…", "publishedAt": "…", "publishedBy": { "id": "…", "name": "Dana" } },
  "unchanged": false,
  "entry": { "kind": "workflow", "name": "support--intake", "version": "8.0.0" },
  "artefacts": [
    { "kind": "workflow", "name": "support--intake", "version": "8.0.0", "hash": "c4…" },
    { "kind": "agent", "name": "support--intake-9be2a1c0", "version": "77fa…", "hash": "77fa…" }
  ],
  "pins": { "designs": { "triage-agent": { "version": 7 } }, "models": { "chat": "route:assistants" } },
  "warnings": [],
  "liveIn": []
}
```

| Answer | Meaning |
|---|---|
| `200` with `unchanged: true` | The draft equals the latest version; that version is returned |
| `409 studio.design.draft_changed` | Someone saved since `draftHash` |
| `422 studio.design.invalid` | `findings`, as in section 2.2, at the publish stage |
| `422 studio.publish.unresolved` | `reference`: the kind, the name and why |
| `422 studio.context.rejected` | Prism-RAG's findings, mapped to nodes |
| `503 studio.context.unavailable`, `503 studio.plane.unavailable` | Retry |

`liveIn` lists the apps whose live version is this design, so that the client can offer "make it live".

`GET /solutions/{solution}/releases` lists a solution's releases (`POST …/releases`, L04, section 7.1), newest first, paged as section 1 says, the cursor being the number to continue below. Whoever may read the solution reads its releases; a solution the caller may not read is `404`, as one that is not there. Each release names the designs it published, by slug and in the order of their slugs, each with the version it gave; a design deleted since keeps its place. The route is not in design 08's list, which has only the release's `POST`; the solution's page lists its releases with it.

```json
{
  "items": [
    {
      "id": "0196…", "number": 2, "publishedAt": "…", "publishedBy": { "id": "…", "name": "Dana" }, "notes": "Adds the refund branch.",
      "publications": [ { "design": "billing", "version": 4 }, { "design": "triage", "version": 9 } ]
    }
  ],
  "nextCursor": "2"
}
```

### 2.4 The node catalogue

`GET /catalog/nodes?kind=flow`

```json
{
  "etag": "W/\"cat-3f9a\"",
  "capabilities": { "context": true, "sandbox": true, "bindings": ["main"] },
  "categories": [ { "id": "flow", "name": "Flow" }, { "id": "logic", "name": "Logic" } ],
  "nodes": [
    {
      "typeId": "switch", "typeVersion": "1", "displayName": "Switch", "description": "Chooses a branch by rules.",
      "category": "logic", "kinds": ["flow"], "role": "step", "provider": "studio",
      "configSchema": { "type": "object", "properties": { "cases": { "type": "array", "items": { "type": "object",
          "properties": { "id": { "type": "string" }, "name": { "type": "string" }, "rule": { "x-accepts": "rule" } } } } } },
      "inputs": [ { "name": "in", "dataType": "any" } ],
      "outputs": [ { "name": "else", "dataType": "any" } ],
      "configuredOutputs": "/cases",
      "outputValues": [ { "name": "case", "type": "string" } ],
      "requestPorts": [], "requires": [], "repeatable": true, "enabled": true,
      "uiHints": { "icon": "branch", "width": "wide" }
    }
  ]
}
```

A node whose requirement the workspace lacks is present with `"enabled": false` and `"disabledReason"`. One the deployment lacks is absent.

The schema annotations the client understands: `x-accepts` (L03, section 2.4), `x-editor` (`textarea`, `template`, `code`, `rule`, `fields`, `secret`, `duration`, `cron`, `json`), `x-order`, `x-group`, `x-visible-when` (a rule over sibling fields), `x-options-from` (a catalogue route whose items are the choices), `x-advanced` (the field sits in the panel's collapsed section). `SchemaAnnotations` of the canvas library is the one reading of them; a descriptor with another `x-` member fails the conformance cases (T5.3).

### 2.5 A flow as a Prism AI Workflow document

`POST /solutions/{solution}/designs/{design}:export-workflow` with `{ "version"? }` (the draft when absent), for any member who may read the design, always answers `200`, never a problem for a flow the format cannot express:

```json
{ "exportable": true, "version": "8.0.0", "blockers": [], "fileName": "intake.workflow.json", "document": { "dsl": "prism.workflow/1.0", "…": "…" } }
```

A draft's version is `0.0.0-draft.<hash>`. When `exportable` is false, `blockers` lists `{ "node"?, "reason" }` for each node that prevents it, and there is no document. A flow's limits are not carried into the document. A written document is audited as `studio.design.exported` (L08, section 7). The command line's `flow export --format prism-workflow` calls this route.

Prism AI Workflow's routes that describe its format (`/dsl/schema`, `/dsl/nodes`, `/dsl/functions`, `/dsl/documents`, `/dsl/validate`, as its `MapDslApi` maps them) are mounted under a workspace at `/api/v1/workspaces/{workspace}/workflow/dsl/*`, need `Create`, and are served only by a host of the role `design` with the components in process. They are the component's own routes, described by its schema and left out of Studio's description.

## 3. Apps and runs

### 3.1 A chat turn

`POST …/apps/{app}/sessions/{session}/messages` (`session` may be `new`)

```json
{ "text": "Where is my refund?", "attachments": [ { "blob": "9c…", "name": "receipt.pdf" } ], "fields": {} }
```

The answer is the event stream of section 4, whose first event is `run.started` with the run and session identifiers. With `Accept: application/json` the answer is `202` with `{ "runId", "sessionId", "events": "<url>" }` and the client attaches separately.

### 3.2 A run by API

`POST …/apps/{app}/runs`

```json
{ "input": { "text": "…", "fields": { "orderId": "A-1009" } }, "session": null, "stream": false, "wait": "PT30S", "dryRun": false }
```

`200`, when the run ended within `wait`:

```json
{
  "run": { "id": "01JG…", "status": "completed", "app": "support-chat", "design": "intake", "version": 8, "mode": "live",
           "startedAt": "…", "finishedAt": "…", "usage": { "inputTokens": 1840, "outputTokens": 212, "cost": "0.0061", "currency": "USD" } },
  "output": { "text": "Your refund was issued on 12 December.", "structured": null,
              "citations": [ { "start": 0, "end": 39, "sources": [1] } ],
              "sources": [ { "id": 1, "kind": "corpus", "documentName": "Refunds 2026.pdf", "pages": [3], "link": "…" } ] }
}
```

`202`, otherwise, with the run and `events`; the `200` carries `events` too, beside `output`. `wait` is at most `PT2M`. A run's `status` is one of `queued`, `running`, `waiting`, `suspended`, `completed`, `failed`, `cancelled`, `expired`.

### 3.3 A run

`GET /runs/{run}`

```json
{
  "id": "01JG…", "status": "waiting", "component": "workflow",
  "app": { "id": "…", "slug": "support-chat" }, "design": { "id": "…", "slug": "intake", "kind": "flow" }, "version": 8,
  "mode": "live", "trigger": "chat", "startedBy": { "kind": "user", "id": "…", "name": "Sam" }, "sessionId": "…",
  "startedAt": "…", "waitingFor": [ { "id": "ap_91…", "kind": "stepApproval", "nodeId": "refund-ok" } ],
  "usage": { "inputTokens": 1840, "outputTokens": 212, "cost": "0.0061", "currency": "USD" },
  "links": { "events": "…", "trace": "…", "canvas": "…/designs/intake/versions/8" }
}
```

`GET /runs/{run}/trace` returns the per-node record for the overlay: for each node its activations with status, port taken, duration, usage, retries and, for a caller who may read content, input and output summaries; and for an agent node its steps, tool calls and retrieved passages. It is assembled from the component's events and records at read time.

### 3.4 The inbox

`GET /inbox?state=waiting`

```json
{ "items": [
  { "id": "wf:ap_91…", "kind": "stepApproval", "runId": "01JG…", "app": "support-chat", "design": "intake", "nodeId": "refund-ok",
    "title": "Approve a refund of 240.00 EUR", "request": { "details": "Order A-1009 …", "allowModification": false },
    "assignees": ["group:finance"], "requireApprovers": 1, "decidedBy": [],
    "policy": "Approval step of the flow", "raisedAt": "…", "expiresAt": "…", "onExpiry": "reject", "canDecide": true }
] }
```

`POST /inbox/{id}/decision` with `{ "decision": "approve" | "reject" | "approve_with_modification", "comment": "…", "modified": {…} }`, and `POST /inbox/{id}/answer` with `{ "values": {…} }`. The identifier's prefix says which queue the item is in (`wf:` Prism AI Workflow's approvals and requests, `ag:` Prism-Agents' pending items, `st:` Studio's own pending changes), and the route forwards the decision there. After an `ag:` or `wf:` prefix come the run and the component's request, base64url-encoded, so that the identifier is one path segment whatever the request's identifier holds. `409 studio.inbox.already_decided` when another approver was first.

A run's own questions are also answered at `POST /runs/{run}/inputs/{requestId}` with `{ "values": {…} }`; a second answer is `409 studio.inbox.already_decided`.

### 3.5 An app's live version

`PUT /apps/{app}/live` with `{ "version": 8, "reason": "…" }`.

| Answer | Meaning |
|---|---|
| `200` | Applied. The body is the app |
| `202` | The workspace requires a second approver: a pending change, also in the inbox |
| `409 studio.app.gate_failed` | An evaluation gate: the set, its latest run for this version, and its result |
| `422 studio.app.version_unknown` | No such version of the app's design |

### 3.6 A workspace's policy

`GET /policy` answers the workspace's own policy, the policy in force and the deployment's bounds, with the version as its entity tag:

```json
{ "version": 2, "policy": { "tools": { "maxRisk": "StateChanging" }, "limitCeiling": { "maxSteps": 40 } },
  "effective": { "version": 2, "maxRisk": "StateChanging", "limitCeiling": { "maxSteps": 40 }, "…": "…" },
  "deployment": { "version": 2, "maxRisk": "Destructive", "limitCeiling": { "maxSteps": 50 }, "…": "…" },
  "projection": [ { "target": "workflow", "state": "pending", "lastError": "…" } ] }
```

`deployment` is the deployment's policy combined with an empty one (L08, section 4.2): the bound beside each field of the editor. `PUT /policy` with `If-Match` answers `412 studio.policy.version_changed` when the version moved, and `studio.policy.exceeds_deployment` with `errors` by field (`limitCeiling.maxSteps`) when a value goes beyond the deployment's.

### 3.7 The audit trail, operations and health

`GET /audit?actor=&action=&target=&run=&from=&to=&cursor=&limit=` answers the workspace's records, oldest first, for administrators and the owner. `target` is a kind or `kind:id`; `from` and `to` are dates or instants, a date as `to` meaning the whole day. The cursor is a sequence of the chain; a page shorter than its limit may still have one, when the search stopped after 5,000 records read:

```json
{ "items": [ { "id": "acme:41", "sequence": 41, "at": "2026-12-01T09:00:00Z", "actorKind": "user", "actor": "ada", "action": "studio.policy.changed",
               "target": "workspace", "targetId": "acme", "outcome": "ok", "run": null, "details": { "version": "3" }, "hash": "…" } ],
  "nextCursor": "42" }
```

`POST /audit:verify` with `{ "from"?, "to"? }` answers `{ "valid": true, "checked": 41, "firstBreak"?: "17", "reason"?: "…" }` at once. `POST /audit:export` with the same body answers `202` with an operation and its address in `Location`; the export is run by the audit store as the person who asked, and its file is at `result.link`, `GET /exports/{id}.jsonl`, for a day.

`GET /operations/{id}` answers any operation of the workspace the caller may see: an audit export (administrators and the owner), a workspace's creation, deletion, suspension or resumption (its members), with its steps as the result:

```json
{ "id": "…", "kind": "audit-export", "state": "succeeded", "progress": 1, "createdAt": "…", "completedAt": "…",
  "result": { "link": "/api/v1/workspaces/acme/exports/….jsonl", "sizeBytes": 18233, "expiresAt": "…" }, "error": null }
```

`GET /system/health` answers, for the workspace's members, each component, the checks of the modules (`provisioning`, `audit-outbox`, `artefact-reader`) and the worst of them; the context layer is never `required` and makes the page `degraded` at worst:

```json
{ "status": "degraded", "checkedAt": "…",
  "components": [ { "name": "prism-gateway", "status": "degraded", "reachable": true, "version": "9.0.0", "supported": false, "required": true,
                    "detail": "Version 9.0.0 is not one this Studio was tested against.", "affects": [ "Answers from models", "…" ] } ],
  "checks": [ { "name": "provisioning", "status": "healthy", "summary": "Every component has the workspace's settings.", "value": 0 } ] }
```

`GET /system/components` lists the same components as a page of `{ id, name, available, reachable, supported, version }`.

### 3.8 Sign-in and the person's own

`GET /auth/options` answers how the deployment signs people in, `{ "tenancy": "multi", "password": true, "passkeys": true, "providers": [ { "id": "corp", "name": "Corporate sign-in" } ] }`, and sets the readable cookie `prism-studio-csrf`, whose value every unsafe request sends back in `X-CSRF-Token` (L08, section 1.1). The cookie is issued again whenever the person signs in or out, since the token is bound to the user.

`POST /auth/sign-in` with `{ "email", "password" }` answers 200 with the person (`Me` below), or, for an account with a second factor, 200 with `{ "mfaRequired": true, "methods": [ "totp", "passkey", "recovery" ] }` and a short-lived cookie that holds the waiting sign-in. `POST /auth/mfa` finishes it with `{ "method": "totp" | "recovery", "code" }` or `{ "method": "passkey", "assertion" }`, the assertion's options coming from `POST /auth/passkey/options`; with `{ "email" }` and no waiting sign-in, that route starts a sign-in with a passkey alone, which `POST /auth/passkey` with `{ "assertion" }` finishes. A refused attempt is `studio.auth.sign_in_failed`; an address or account past its limit of failures is `studio.rate_limited` with `Retry-After`. `GET /auth/oidc/{provider}?return=` sends the browser to an identity provider, which returns it to `/auth/oidc/{provider}/callback`.

`GET /me` and `PATCH /me` (`{ "name"?, "locale"? }`) answer:

```json
{ "id": "…", "name": "Priya Patel", "email": "priya@example.com", "locale": "en-GB", "isOperator": false, "canCreateWorkspaces": true,
  "workspaces": [ { "id": "acme", "slug": "acme", "name": "Acme", "role": "builder" } ], "mfa": { "enrolled": true, "methods": [ "totp", "recovery" ] },
  "session": { "idleExpiresAt": "…", "absoluteExpiresAt": "…" } }
```

`GET /me/sessions` lists `{ id, current, agent, address, createdAt, lastSeenAt }`; `DELETE /me/sessions/{session}` ends one and `DELETE /me/sessions` every one, this one too. `POST /me/mfa/totp` answers `{ "secret", "uri" }` and `POST /me/mfa/totp:confirm` with `{ "code" }` answers `{ "recoveryCodes" }` for a first second factor. `POST /me/passkeys/options` gives a registration's options and `POST /me/passkeys` with `{ "name", "attestation" }` answers the passkey, with `recoveryCodes` when it is the first second factor.

### 3.9 Workspaces, members and invitations

`GET /workspaces` lists the workspaces of the person signed in, `{ "items": [ { "id": "acme", "slug": "acme", "name": "Acme", "state": "active", "role": "builder" } ] }`, the role being the strongest of their own and their directory groups'. `POST /workspaces` with `{ "slug", "name" }` answers 202 with the creation's operation, followed through `GET /workspaces/{workspace}/provisioning`; the person is its owner. A taken address is `studio.validation` with 422 and the error `{ "field": "slug", "code": "taken" }`; a malformed one is `studio.validation` with 400. Where the deployment does not let people create workspaces (`Me.canCreateWorkspaces` false), it is `studio.auth.forbidden`.

`GET /workspaces/{workspace}` answers the workspace as above; `PATCH` with `{ "name" }` renames it (an administrator or the owner). A workspace being provisioned answers this route, its provisioning and `POST /provisioning:retry` only; a suspended one answers reads by an administrator or the owner; any other request is `studio.workspace.not_active`. A person who is not a member is answered 404, as if the workspace did not exist.

`GET /members` lists `{ id, person: { id, name, email }, role, groups, joinedAt }`, `groups` naming the directory groups that give the person a role here. `PATCH /members/{member}` with `{ "role" }` changes a role (an administrator, below owner; only the owner makes or unmakes an owner) and `DELETE /members/{member}` removes a member, or lets the caller leave. A change that would leave no owner is `studio.workspace.last_owner`; a member through a group only is taken out of the group in the directory.

`POST /invitations` with `{ "emails": [ … ], "role": "viewer" | "builder" | "admin" }` answers 201 with the invitations, `{ id, email, role, invitedBy, invitedAt, expiresAt }`, each sent by email with a token that only its hash is kept of; an address invited again gets a new invitation in place of the old, and a member's address is refused. `GET /invitations` lists the pending ones and `DELETE /invitations/{invitation}` revokes one. `POST /api/v1/invitations:accept` with `{ "token" }`, by the person signed in with the invited address, makes them a member with the invitation's role and answers the workspace; a used, revoked or expired token is `studio.invitation.invalid`. Under invitation-only registration, `POST /auth/register` with `invitationToken` admits that address.

The operator's routes need `Me.isOperator`: `GET /admin/workspaces` lists `{ slug, name, state, owners, members }` for every workspace; `POST /admin/workspaces/{workspace}:suspend` (`{ "reason"? }`) and `:resume` answer the workspace; `DELETE /admin/workspaces/{workspace}` answers 202 with the deletion's operation; `GET /admin/policy` answers the deployment's policy.

### 3.10 Groups and grants

`GET /groups` lists the directory groups the workspace knows, `{ "items": [ { "id", "name", "source": "local" | "provider", "role"?, "members": [ userId ] } ] }`, `role` (viewer, builder or admin) being what the group's members hold here and absent when it holds none. `POST /groups` with `{ "name", "source"?, "role"?, "members"? }` answers 201 with the group: a provider's group (the default) is found by the name or id the provider sends, ignoring case, or made with that name as its provider id so that the provider's sign-ins and SCIM find it, and takes its members from the provider; Studio's own group (`"source": "local"`) is made with the members given, people with an account. A group the workspace knows already is `studio.validation` with the error `{ "field": "name", "code": "taken" }`. `PATCH /groups/{group}` with `{ "role"?, "members"? }` sets the role (a string), takes it away (`null`) or keeps it (left out), and replaces the members of Studio's own group; `DELETE /groups/{group}` takes the group and its role out of the workspace, and the group stays in the directory. The four routes need `ManageMembers`.

`GET /grants`, optionally with `resourceKind` and `resourceId`, lists `{ id, resource: { kind, id }, subject: { kind: "user" | "group", id, name }, role: "reader" | "editor" | "owner", grantedBy, grantedAt }`. `POST /grants` with `{ "resourceKind", "resourceId", "subjectKind", "subjectId", "role" }` answers 201 with the grant, or changes the role the subject holds on the resource already; `DELETE /grants/{grant}` removes one. Granting, removing and reading a resource's grants need `Grant` on it: workspace-wide for an administrator and the owner, and on one resource for whoever holds a grant of owner on it or its parent; reading every grant needs it workspace-wide. A grant to a person who is not a member is `studio.validation` with the error `{ "field": "subjectId", "code": "not_a_member" }`, and one to a group that does not exist has the code `unknown`.

### 3.11 A draft's test run and a node run alone

`POST …/designs/{design}/draft:run` with `{ "draftHash": "5d1c…e0", "input": { "text": "Where is my refund?" } }` publishes the draft as a test (L04, section 9: no version row, artefacts that expire in an hour, a flow's version `0.0.0-test.<first 16 of the hash>`) and runs it as the builder with the mode `test` and the trigger `editor`, without an app or a session. The answer is the run's event stream (section 4); only the builder who started the run reads it afterwards. A missing message is `400 studio.validation` (`input.text`); a hash that is not the draft's, `409 studio.design.draft_changed`; findings that block a test, `422 studio.design.invalid`.

`POST …/designs/{design}/draft/nodes/{node}:run` runs one node of a flow's draft alone:

```json
{ "draftHash": "5d1c…e0",
  "input": { "lookup": { "body": { "status": "shipped" } }, "sys": { "query": "Where is A-1009?" }, "conv": { "tier": "gold" } },
  "fromRun": "01JG…" }
```

The input is the values of what the node's configuration refers to, by reference root: another node's id for its outputs, `loop` and `item` inside a container, `sys` and `conv`. A root the node does not read is ignored, and one it reads that is given nothing is null. The node is cut out into a flow of its own: the draft's begin with its mode (not its form), then the node, which ends the run. Each root other than `sys`, `conv` and `env` becomes a conversation variable of that flow whose default is the value given, and the node's references to it are rewritten to that variable (`{{lookup.body}}` to `{{conv.in_lookup.body}}`); its templates, filters and tags are otherwise kept, so that it runs as its draft says. The values under `conv` become the defaults of the variables the draft declares; `sys.query`, or else the `query` of the begin node's value, is the run's message. An error branch, which leads out of the node, becomes a failure. The flow is validated at the test stage, resolved, compiled and published as a test, and run as the builder as `draft:run` is; the answer is the same event stream.

`fromRun` names an earlier run of this design, which the caller can read with its content: its trace (section 3.3) gives each node's last recorded output under its id, begin's holding the query, and a value in `input` replaces the trace's for its root. A summary the trace cut at 2,000 characters is taken as it was recorded.

| Answer | When |
|---|---|
| `200` `text/event-stream` | The run's events |
| `400 studio.validation` | No `draftHash`; an `input` that is not an object, or whose `sys` or `conv` is not one; a `fromRun` of another design (`fromRun`) |
| `403 studio.auth.forbidden` | The caller may not read the content of the run `fromRun` names |
| `404 studio.not_found` | No such design, node (`node`) or run the caller can read |
| `409 studio.design.draft_changed` | The hash is not the draft's |
| `422 studio.node.not_runnable` | The design is not a flow, or the node is begin or a container, whose body is other nodes (`node`) |
| `422 studio.design.invalid` | The cut-out flow has findings that block a test |

## 4. Events of a run

Every stream of a run carries these. `id` is `<sequence>.<index>` (L07, section 4.3) and is absent for a transient event.

| `event` | `data` |
|---|---|
| `run.started` | `{ "runId", "sessionId"?, "design", "version", "mode" }` |
| `run.resumed` | `{ "runId" }` |
| `node.started` | `{ "nodeId", "nodeName"?, "step", "parentNodeId"?, "input"? }`. `input` is what the node was given, for the overlay of a test |
| `node.completed` | `{ "nodeId", "port", "durationMs", "usage"?: { "inputTokens", "outputTokens", "cost"?, "currency"? }, "retries"?, "output"? }`. `output` is what the node gave |
| `node.failed` | `{ "nodeId", "code", "message", "handled", "durationMs" }` |
| `content.delta` | `{ "text", "nodeId"?, "messageId" }`. Transient |
| `reasoning.delta` | `{ "text", "nodeId"? }`. Transient |
| `message.snapshot` | `{ "messageId", "text" }`. Sent once after a reconnection in mid-answer |
| `tool.started` | `{ "toolCallId", "name", "nodeId"?, "arguments"? }` |
| `tool.completed` | `{ "toolCallId", "status": "ok" \| "error" \| "denied", "durationMs", "result"? }` |
| `retrieval.completed` | `{ "nodeId"?, "count", "sources": [ { "id", "documentName", "pages", "score" } ] }` |
| `agent.delegated`, `agent.returned` | `{ "from", "to", "runId" }` |
| `agent.handoff` | `{ "from", "to" }` |
| `guardrail.verdict` | `{ "guardrail", "stage", "verdict": "allowed" \| "changed" \| "blocked" \| "escalated" }` |
| `approval.requested` | `{ "requestId", "inboxId", "title", "details"?, "assignees", "expiresAt"?, "canDecide" }` |
| `approval.decided` | `{ "requestId", "decision", "decidedBy" }` |
| `input.requested` | `{ "requestId", "inboxId", "prompt", "schema" }` |
| `input.received` | `{ "requestId" }` |
| `attachment` | `{ "name", "mediaType", "sizeBytes", "link" }` |
| `usage` | `{ "inputTokens", "outputTokens", "cost"?, "currency"?, "byModel": [ … ] }` |
| `citations` | `{ "citations": [ { "start", "end", "sources": [n] } ], "sources": [ { "id", "kind", "documentId"?, "documentName", "datasetId"?, "pages", "positions", "score", "sourceUrl"?, "link" } ] }` |
| `message.completed` | `{ "messageId", "text", "structured"?, "citations"?, "attachments"? }` |
| `run.suspended` | `{ "reason": "approval" \| "input" \| "operator" \| "event" \| "timer", "waitingFor": [ … ] }` |
| `run.completed` | `{ "runId", "status": "completed", "durationMs" }` |
| `run.failed` | `{ "runId", "code", "message", "retryable", "nodeId"? }` |
| `run.cancelled` | `{ "runId", "reason"? }` |
| `events.dropped` | `{ "count" }`. The client fetches the run and its trace |
| `reconnect` | `{}`. The server is stopping; reconnect with the last id |
| `warning` | `{ "code", "message" }`. For instance a citation that could not be attributed |

`arguments` and `result` of a tool, a node's `input` and `output`, and the text of content events, are present only for a caller who may read the run's content (L07, section 4.4).

A draft's test run uses the same stream. The overlay needs nothing else.

## 5. Other streams

| Route | Events |
|---|---|
| `GET …/designs/{design}/draft/events` | `draft.saved` (revision, hash, by whom), `draft.locked`, `draft.unlocked`, `design.published`. For a second person who has the canvas open read-only |
| `GET /inbox/events` | `inbox.added`, `inbox.removed` |
| `GET …/context/{binding}/datasets/{id}/events` | Prism-RAG's own ingestion progress, forwarded |
| `GET /operations/{id}/events` | `operation.progress`, `operation.completed`, `operation.failed` |

## 6. Errors

```json
{
  "type": "https://prism.example/errors/studio.design.draft_changed",
  "title": "The draft was changed by someone else.",
  "status": 409,
  "code": "studio.design.draft_changed",
  "detail": "Dana saved this design at 10:02.",
  "retryable": false,
  "traceId": "4bf9…",
  "errors": [ { "field": "document", "code": "…", "message": "…" } ],
  "current": { }
}
```

| Code | Status | When |
|---|---|---|
| `studio.validation` | 400, 422 | A refused body, with `errors` by field: 400 for a malformed value, 422 for one that is well formed and cannot be taken (a slug already taken) |
| `studio.internal` | 500 | An error nobody foresaw. The body carries the trace identifier and nothing of the cause |
| `studio.auth.required`, `studio.auth.mfa_required` | 401 | No credential, or the second factor is pending |
| `studio.auth.sign_in_failed` | 401 | The email and password, or the code, do not match. The same for an account that does not exist (L08, section 1.1) |
| `studio.auth.forbidden` | 403 | The caller lacks the permission. The body names the permission, never the resource's existence |
| `studio.auth.component_refused` | 403 | A component refused what Studio's role map allowed. A defect |
| `studio.auth.forgery_failed`, `studio.auth.https_required` | 400 | An unsafe request without the forgery token of `prism-studio-csrf` in `X-CSRF-Token`; credentials over plain HTTP outside development (section 3.8) |
| `studio.auth.registration_closed`, `studio.auth.email_unconfirmed`, `studio.auth.token_invalid`, `studio.auth.second_factor_expired`, `studio.auth.external_provider_unknown`, `studio.auth.external_state_invalid`, `studio.auth.external_email_unverified`, `studio.auth.external_failed`, `studio.auth.bootstrap_unavailable`, `studio.auth.bootstrap_code_invalid` | 400, 401, 403, 409 | The Identity module's refusals of sign-in, registration, its emailed links, external sign-in and the bootstrap (T4.1) |
| `studio.mfa.code_invalid`, `studio.mfa.not_started`, `studio.mfa.not_enrolled`, `studio.mfa.passkey_invalid`, `studio.mfa.passkey_not_found`, `studio.user.email_taken`, `studio.user.password_mismatch`, `studio.user.last_platform_admin`, `studio.user.not_found` | 400, 404, 409 | A second factor's setup and an account's (T4.1) |
| `studio.workspace.not_active` | 409 | Provisioning, suspended or being deleted |
| `studio.workspace.last_owner` | 409 | The change would leave the workspace without an owner (section 3.9) |
| `studio.invitation.invalid` | 422 | The invitation's token has expired, was revoked or was already used (section 3.9) |
| `studio.not_found` | 404 | Also for a resource the caller may not see |
| `studio.design.draft_changed` | 409 | Section 2.1 |
| `studio.design.locked` | 423 | Another person holds the lock and the request did not take it over |
| `studio.design.invalid` | 422 | Findings |
| `studio.design.too_large`, `studio.design.unreadable` | 413, 422 | Section 2.1 |
| `studio.node.not_runnable` | 422 | A node that does not run alone: of a design that is not a flow, begin, or a container (section 3.11) |
| `studio.publish.unresolved`, `studio.publish.conflict`, `studio.publish.artefact_collision` | 422, 409, 500 | L04, section 7 |
| `studio.context.not_installed` | 409 | The deployment has no Prism-RAG |
| `studio.context.unavailable` | 503 | It has one, and it does not answer. Retryable |
| `studio.context.rejected` | 422 | Prism-RAG refused the templates |
| `studio.catalogue.in_use` | 409 | Deleting an item that a live version pins. The body lists the versions |
| `studio.mcp.tools_changed` | 409 | A server's tool list differs from the accepted one |
| `studio.policy.exceeds_deployment` | 422 | The rule, the value asked, the value allowed. Also a component's `settings.exceeds_deployment` (L06, section 4) |
| `studio.model.bad_target` | 422 | A model target that does not parse |
| `studio.app.not_live`, `studio.app.disabled` | 409 | — |
| `studio.app.gate_failed`, `studio.app.version_unknown` | 409, 422 | Section 3.5 |
| `studio.session.busy`, `studio.session.waiting` | 409 | L07, section 2 |
| `studio.inbox.already_decided`, `studio.inbox.not_assigned` | 409, 403 | — |
| `studio.rate_limited` | 429 | With `Retry-After` |
| `studio.idempotency.mismatch` | 409 | A start repeated under its `Idempotency-Key` with a different body; the same body answers the run the key started (L07, section 1) |
| `studio.plane.unavailable`, `studio.plane.unsupported`, `studio.plane.version_conflict` | 503, 501, 409 | L06, section 4 |
| `studio.plane.invalid_request` | 400 | A request a plane cannot pass on to its component as it stands (L06, section 4) |
| `studio.webhook.signature`, `studio.webhook.replay` | 401, 409 | L07, section 7.2 |
| `studio.import.unmapped` | 422 | A package needs something the target lacks; the body lists what |
| A component's code (`model.*`, `quota.*`, `gateway.*`, Prism AI Workflow's `workflow.*`, a run's end reason, a node's `node.*` and `run.*` code) | The component's | Passed through unchanged, with its `retryable`, and `Retry-After` when the component names one. Prism AI Workflow's refusals by an instance's state keep its terms (`workflow.already_terminal`, `workflow.invalid_state`, `workflow.running`) |

Codes are stable. A message is for a person, in the caller's language, and may change. A client decides by `code` and `retryable`, never by `status` alone or by text.

## 7. The runtime's routes

For a runtime host that is not given access to the schema. A service token of the audience `prism-studio` is required, its subject must be on the configured list of runtime hosts (`Prism:Studio:Artefacts:RuntimeHosts`), and its workspace must be the path's. The artefacts and blobs are the design part's; a run's identity and passages are the apps part's, where the Apps module answers them over the schema. None is in the public description, and none takes audit: a passage is a run's working data, not a change a person made.

| Route | Answer |
|---|---|
| `GET /api/v1/runtime/artefacts/{workspace}/{kind}/{name}/{version}` | `200` with the canonical bytes as `application/json`, and the headers `X-Content-Hash`, `X-Schema`, `X-Expires-At` (a test artefact), `Cache-Control: immutable` (a published one). `404` when there is none |
| `GET /api/v1/runtime/artefacts/{workspace}/agent/{name}` | The single version under a pinned name; `404` for any other name |
| `GET /api/v1/runtime/blobs/{workspace}/{hash}` | The blob. The caller checks the hash |
| `GET /api/v1/runtime/runs/{workspace}/{run}/identity` | The apps part. `200` with `{ "principal": { "subject", "kind", "groups", "permissions" }, "datasets" }`, who the run acts for as `RunIdentities` finds it from the run's link (a person with their groups, an app with its scope, a child run its parent's); `204` for a run with none, never `404` |
| `GET /api/v1/runtime/runs/{workspace}/{run}/passages` | The apps part. `200` with `{ "passages": [ { "number", "binding", "chunk", "ref" } ] }` in order of number; none for a run that retrieved nothing |
| `POST /api/v1/runtime/runs/{workspace}/{run}/passages` | The apps part. Records `{ "passages": [ … ] }`, at most 1,000, each a number of at least 1, a binding's name, a chunk of at most 500 characters and an optional `ref` of at most 4,000; a number already recorded keeps what was recorded first. `204`; `400` with `studio.validation` for what `run_passages` cannot hold |
| `POST /api/v1/runtime/audit` | Not offered: audit travels the other way, from the design part's outbox to the writer in the runtime host |
