# 02 — Domain and Data Design

What Prism AI Studio stores, in which tables, and under which rules. Everything is in one PostgreSQL schema, `prism_studio`.

## 1. The model in one page

```mermaid
erDiagram
    WORKSPACE ||--o{ MEMBER : has
    WORKSPACE ||--o{ SOLUTION : holds
    WORKSPACE ||--o{ CATALOGUE_ITEM : "sets up"
    WORKSPACE ||--o{ CONTEXT_BINDING : "connects to Prism-RAG"
    SOLUTION ||--o{ DESIGN : contains
    SOLUTION ||--o{ RELEASE : publishes
    SOLUTION ||--o{ APP : exposes
    DESIGN ||--|| DRAFT : "is edited as"
    DESIGN ||--o{ DESIGN_VERSION : "is published as"
    DESIGN_VERSION ||--o{ ARTEFACT : "compiles to"
    DESIGN_VERSION }o--o{ DESIGN_VERSION : "pins"
    DESIGN_VERSION }o--o{ CATALOGUE_VERSION : "pins"
    RELEASE ||--o{ DESIGN_VERSION : groups
    APP }o--|| DESIGN_VERSION : "live version"
    APP ||--o{ SESSION : serves
    APP ||--o{ TRIGGER : "is started by"
    SESSION ||--o{ MESSAGE : records
    SESSION ||--o{ RUN_LINK : "points at runs"
    CATALOGUE_ITEM ||--o{ CATALOGUE_VERSION : versions
```

*Figure 1. The main records. A run itself is not Studio's: `RUN_LINK` holds the identifier of a run in Prism-Agents or of an instance in Prism AI Workflow.*

## 2. Aggregates

| Aggregate | Module | Invariants |
|---|---|---|
| `User` | Identity | One normalised email. A sign-in method of at least one kind. A disabled user holds no session |
| `Workspace` | Workspaces | A slug that never changes: it is the tenant identifier. At least one owner. A state: active, suspended, being deleted |
| `WorkspacePolicy` | Workspaces | Each value is within the deployment's ceiling. A version that rises with every change |
| `Solution` | Design | A slug unique in its workspace. Deleting it deletes its drafts and hides its versions; versions a live app names stay |
| `Design` | Design | A kind that never changes. A slug unique in its solution, across kinds. One draft |
| `DesignVersion` | Publishing | Immutable. A number that rises by one within its design. The hash of its document and of each artefact. Every reference pinned |
| `Release` | Publishing | The versions it names were published in its transaction |
| `CatalogueItem` | Catalogue | A kind (tool, MCP server, skill, prompt, guardrail, sandbox profile). A slug unique in its workspace and kind |
| `CatalogueVersion` | Catalogue | Immutable for the kinds that a design pins: skill and prompt. Tools, MCP servers, guardrails and sandbox profiles are pinned by content hash in the artefact, not by a version row |
| `ContextBinding` | Catalogue | A workspace's connection to one Prism-RAG deployment: in process, or an address and a credential name |
| `App` | Apps | A kind (chat, API, schedule, webhook, channel, search). The design it serves is of a kind its own kind allows. A live version that belongs to that design |
| `Session` | Apps | One app, one user or anonymous visitor. The session identifier that Prism-Agents was given |
| `Trigger` | Apps | A schedule or a webhook of one app. A schedule has a time zone. A webhook has a secret name and a replay window |

## 3. Tables

*Moved* names the table of Prism-RAG it comes from, with its migration history squashed into Studio's first migration.

### 3.1 Identity and workspaces

| Table | Holds | Origin |
|---|---|---|
| `users`, `user_logins`, `user_passkeys`, `user_tokens`, `user_sessions` | Accounts and how they sign in | Moved |
| `scim_tokens`, `scim_users`, `groups`, `group_members`, `group_workspace_roles` | Provisioning and groups | Moved |
| `workspaces`, `workspace_members`, `invitations` | Workspaces and who is in them | Moved |
| `workspace_policies` | A workspace's policy and its version | New |
| `workspace_provisioning` | For each component, whether the tenant was prepared, at which version, and the last error | New |
| `api_keys`, `embed_tokens` | Hashes with a lookup prefix, a scope, an expiry | Moved |
| `resource_grants` | A role for a principal on a solution, design, catalogue item or app | Moved; its resource kinds change |
| `host_data_protection_keys` | The key ring for cookies and tokens | Moved |

### 3.2 Design and publishing

| Table | Key | Main columns | Origin |
|---|---|---|---|
| `solutions` | `id` | `workspace_id`, `slug`, `name`, `description`, `owner_user_id`, `sharing_scope`, `tags`, `deleted_at` | New |
| `designs` | `id` | `workspace_id`, `solution_id`, `kind`, `slug`, `name`, `latest_version`, `deleted_at` | Adapted from `agents` |
| `drafts` | `design_id` | `document` jsonb, `document_hash`, `updated_by`, `updated_at`, `lock_holder`, `lock_until` | Adapted from the draft columns of `agents` |
| `draft_history` | `design_id`, `sequence` | `document_hash`, `document` jsonb, `saved_by`, `saved_at`; trimmed to the last 50 and to 30 days | New |
| `design_versions` | `id` | `design_id`, `number`, `document` jsonb, `document_hash`, `notes`, `pins` jsonb, `policy_version`, `studio_version`, `published_by`, `published_at`, `release_id` | Adapted from `agent_versions` |
| `releases` | `id` | `solution_id`, `number`, `notes`, `published_by`, `published_at` | New |
| `published_artefacts` | `workspace_id`, `kind`, `name`, `version` | `content` (the canonical bytes), `content_hash`, `schema`, `design_version_id`, `published_at`, `test_expires_at` | New |
| `solution_templates` | `id` | `slug`, `name`, `category`, `requires_context`, `package` jsonb; built-in rows have no workspace | Adapted from `agent_templates` |

`published_artefacts` is the read model of the runtime pack, and the one table it reads.

| Column | Rule |
|---|---|
| `kind` | `agent` or `workflow` |
| `name` | What the component is asked for: `<solution>--<design>`, from the two slugs. A solution's slug has at most 24 characters and a design's at most 36, and neither holds two hyphens in a row, so the name fits the 64 characters and the pattern `^[a-z][a-z0-9-]{0,63}$` that Prism AI Workflow asks of a name, and cannot be read two ways |
| `version` | For an agent, the SHA-256 of the workspace's identifier and its plan, in lower-case hexadecimal ([document 04](04-compilation-and-publishing.md), section 2). For a workflow, the design version's number as `n.0.0`, which is the semantic version Prism AI Workflow asks for |
| `content` | The plan ([document 04](04-compilation-and-publishing.md)) |
| `test_expires_at` | Null for a published artefact. Set for one made by a test run of a draft, which is deleted after it |

A row is never updated. A second publication of identical content finds the row and adds nothing.

### 3.3 Catalogue

| Table | Holds | Origin |
|---|---|---|
| `tools` | A tool registration: its source (built-in, HTTP, OpenAPI operation, MCP), descriptor, risk class, credential kinds | Adapted from the tool catalogue of module Agents |
| `tool_credentials` | A named credential of a kind, as a reference to the secret store | Moved |
| `mcp_servers` | Name, address, header secret names, default risk, allowed tools, pinned tools hash | Moved |
| `skills`, `skill_versions`, `skill_files` | A skill, its versions by content hash, its files as blob references | New, in the shape of Prism-RAG's skill index, which stays there as its skill library |
| `prompts`, `prompt_versions` | Reusable instructions with variables | New |
| `guardrail_choices` | Which guardrails a workspace offers and requires, each with its settings | New |
| `sandbox_profiles` | Name, isolation level, limits, allowed destinations, idle limit | New |
| `context_bindings` | A workspace's connections to Prism-RAG | New |
| `blobs` | Content-addressed files of Studio's own: skill files, attachments, avatars, exports | Adapted from the blob table of Knowledge |

Studio keeps no table for models. Connections, routes, defaults and quotas are Prism Gateway's tenant settings, and Studio edits them there.

### 3.4 Apps

| Table | Holds | Origin |
|---|---|---|
| `apps` | Kind, design, live version, access rule, settings of its kind, evaluation gate | Adapted from `assistants`, `search_apps` and the publishing columns of `agents` |
| `app_live_history` | Each change of the live version: from, to, by whom, why | New |
| `sessions` | App, user or visitor, title, the session identifier given to Prism-Agents, variables, last activity | Moved: `agent_sessions`, `conversations` |
| `messages` | The transcript for display: role, text, citations, attachments, the run it belongs to | Moved: `session_messages`, `messages` |
| `run_links` | A run of Studio's records: app, design version, session, the run identifier, which component runs it, test or live, started by | New |
| `attachments` | Files a user gave to a session | Moved: `attachments`, `chat_attachments` |
| `feedback` | A rating and a comment on a message | Moved from `messages` |
| `schedules` | Cron expression, time zone, input, next due time, lease | Moved: `agent_schedules` |
| `webhooks`, `webhook_calls` | Method, security kind, secret name, allow-list; the calls received | Moved: `agent_webhooks`, `webhook_calls` |
| `channels`, `channel_conversations` | A channel of an app and its platform sessions | Moved |

### 3.5 Operate and infrastructure

| Table | Holds | Origin |
|---|---|---|
| `evaluation_sets`, `evaluation_cases`, `evaluation_runs`, `evaluation_results` | Sets for agents, teams and flows, and their runs | New, in the form of `PrismAI.Agents.Evaluation` |
| `settings`, `workspace_settings` | Deployment and workspace settings of Studio | Moved |
| `operations` | Long-running operations and their progress | Moved |
| `webhook_subscriptions`, `webhook_deliveries` | Outbound webhooks | Moved |
| `retention_rules` | What a workspace keeps for how long | Moved |
| `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info`, `jobs`, `leases` | Infrastructure | Moved |

## 4. Tenancy in the data

| Rule | How |
|---|---|
| Every table a workspace owns has `workspace_id` | A convention test fails on a table without it that is not on the short list of deployment tables (`users`, `user_*`, `settings`, `host_data_protection_keys`, `schema_info`, built-in `solution_templates`) |
| Row-level security is forced on each | A policy that compares `workspace_id` with a session setting, set from the ambient workspace at the start of each unit of work. The suite contract is to fix one pair of session settings for all components and has not yet; Studio uses the pair Prism-Agents proposes, behind one constant |
| The runtime pack reads across no workspace | Its one query names the workspace, the kind, the name and the version |
| A user is of the deployment, not of a workspace | Their membership is the join. A person who leaves a workspace keeps the account and loses the rows |
| The operator's cross-workspace views | Run under a system scope that is named in the audit record, as Prism AI Workflow's `BeginSystem` does |

## 5. Drafts

| Topic | Design |
|---|---|
| Saving | The client sends the document with the hash it started from. The server stores it when that hash is the current one, and answers `409` with the current hash and document otherwise (STU-SOL-4). The client then shows the difference and offers to keep either or merge by node |
| Frequency | On change, debounced to two seconds, and before a test run or a publication |
| Lock | Advisory. Opening a draft takes a lock for two minutes, renewed while the editor is open. A second person sees who holds it and can open read-only or take it over. The hash rule above is what protects the data; the lock only avoids surprises |
| History | Each save that differs is kept in `draft_history`, so that a builder can step back before the last publication |
| Size | A document is refused above 2 MB or 1,000 nodes |

## 6. Versions and pins

A version's `pins` records what each reference of the document resolved to at publication.

```json
{
  "designs":   { "billing-agent": { "version": 7, "artefact": "9f2c…" } },
  "skills":    { "refund-policy": "3b1e…" },
  "prompts":   { "house-style": 4 },
  "tools":     { "crm.lookup": "c0a7…" },
  "guardrails":{ "pii.mask": "7d55…" },
  "sandbox":   { "python-default": "e19a…" },
  "context":   { "support-kb": { "binding": "main", "retrieval": "support-kb@5", "templates": ["contracts@3"] } },
  "models":    { "chat": "route:assistants", "fallbacks": ["openai/gpt-…"] }
}
```

| Kind of reference | Pinned to | Why |
|---|---|---|
| Another design | Its version and the hash of its artefact | A team always runs the agents it was tested with |
| A skill, a prompt | A version | Their text decides behaviour |
| A tool, a guardrail, a sandbox profile | The hash of its registration, copied into the artefact | A later change of the registration does not change a published version |
| A model | The route or default it names, by name | The workspace decides what a route means, and may change it without republishing. That is the purpose of a route |
| A secret | Its name | The value is never in a version |
| A context layer | The binding, and the identities of the templates | Prism-RAG holds them, immutable |

## 7. Deletion and retention

| Record | When it goes |
|---|---|
| A draft, its history | With its design |
| A design version and its artefacts | Never while an app names it as live, or a run that is kept refers to it. Otherwise when its design is deleted and the workspace's retention for versions has passed |
| A test artefact | At `test_expires_at`, one hour after it was made |
| A session and its messages | By the workspace's retention, or when its user asks. Studio then asks Prism-Agents to delete the session, and Prism-RAG to forget the user's memory where the app wrote any |
| A workspace | In one operation: Studio marks it as being deleted, calls each component's erasure for the tenant, records what each reported, then deletes its own rows. A component that fails leaves the operation resumable, and the workspace suspended |
| An audit record | By the audit store's own retention, which Studio does not shorten |

## 8. Migrations

- One baseline migration creates the schema as this document describes it. The history of the moved tables in Prism-RAG is not carried, because nothing was released from it.
- From then on, versioned SQL migrations, applied by `Prism.Studio.Migrator` before a new version starts. A host refuses a schema it does not support.
- The migrator of the suite's host applies each component's migrations in the order Prism Gateway, Prism AI Workflow, Prism-Agents, Prism-RAG, Studio.
