# Administration

**Level:** Intermediate → Advanced · **Status:** Partly available — the admin console (users, workspaces, runtime settings, system status, plugins, the code sandbox, dead-lettered jobs and the audit log viewer) is available (WP-9.2, awaiting review), with the runtime settings, the audit log and the `admin` CLI commands of WP-1.11 and WP-1.12; usage, quotas, retention, workspace export and the deletion check are available with WP-2.7 and WP-9.3 (awaiting review); per-workspace trace export with WP-9.8 (awaiting review, [below](#per-workspace-trace-export)); the remaining `admin` CLI commands and the rotation of the secret store's keys with WP-9.4 (awaiting review, [below](#the-cli)); requiring two-step verification, resetting a user's second factors and provisioning users and groups over SCIM with WP-10.1 (R5, in review, [below](#provisioning-users-and-groups-with-scim))

## In short

A **platform administrator** looks after the whole installation, across all workspaces, from the **admin console**: they manage every account and workspace, change runtime settings (the log level and the registration mode among them) without restarting anything, watch the health of the dependencies, the hosts and the queues, see every plugin with its health and the state of its settings, choose the code sandbox, re-drive or discard the jobs the workers gave up on, and read and export the tamper-evident audit log. Usage and quotas arrive with WP-9.3 (R3).

This page is about administering a *running* installation from inside the product. Installing, configuring and monitoring the servers is covered in [Operating Prism-RAG](../operate/README.md).

## Key ideas

| Idea | What it means |
|---|---|
| **Platform administrator** | A user with the platform-administration flag (`isPlatformAdmin` in the profile). The first one is created at [bootstrap](workspaces-and-accounts.md#getting-started-on-a-new-installation). This is separate from being Owner or Admin of a workspace. |
| **Workspace admin** | The Owner and Admin roles inside one workspace. They manage that workspace's members, model providers, connectors and usage, not the platform. |
| **Runtime setting** | A typed value (a limit, a flag) stored in the database and changed through the API, taking effect on every host at once, without restart. Different from start-up configuration (`appsettings.json`, environment variables), which needs a restart. |
| **Audit log** | An append-only record of security-relevant actions: who did what, to what, in which workspace, from where, and whether it worked. Each record carries a hash of the one before, so a changed or removed record shows. |
| **Host and role** | One build runs as different hosts (API, worker) depending on their configured **roles**. See [System overview](../architecture/system-overview.md). |
| **Plugin inventory** | Every plugin present in a host, loaded or not, with its version, kind, the ports it implements, its providers, its health and whether its settings are valid. |
| **Heartbeat** | Every 15 seconds each host records that it is alive, with its roles, version and the queues it serves (table `host_heartbeats`). A host silent for more than 30 seconds is shown as **missing**. |
| **Dead letter** | A job the workers gave up on after its last attempt, kept with its error until an administrator re-drives or discards it. |

## The admin console

*Available (WP-9.2).* A platform administrator sees **Administration** and **System status** in the web client's navigation; every page of the console links to the others. Anyone else who opens an admin address is sent to the home page, and a visitor without a session to the sign-in page. Every change asks for a confirmation first and is audited.

| Page | Address | What it does |
|---|---|---|
| Settings | `/admin/settings` (also `/admin`) | The runtime settings catalogue: each setting with its value or default and what it governs; **Change** opens a dialog fitted to its type (a choice, a number, a switch, text or JSON) with **Reset to default** |
| Users | `/admin/users` | Search by address or name and filter by status; create an account; activate or deactivate; set a password; make or remove a platform administrator; delete |
| Workspaces | `/admin/workspaces` | Every workspace with its owner and member count; delete one that is not personal |
| System status | `/admin/status` | Dependencies, hosts, queues, work in flight and the model providers' circuits |
| Plugins | `/admin/plugins` | The plugin inventory, with the validation error of a misconfigured plugin |
| Sandbox | `/admin/sandbox` | The code sandbox provider and its settings, and a test with a trivial script (FR-ADM-004) |
| Dead-lettered jobs | `/admin/jobs` | Jobs given up on, with their error and payload summary; re-drive or discard |
| Audit log | `/admin/audit` | Records filtered by action, workspace and time, and the export of the range as JSON lines |
| Provisioning | `/admin/provisioning` | The identity providers' provisioning tokens (make, shown once, revoke), and the groups they provisioned with the workspace roles each grants ([SCIM](#provisioning-users-and-groups-with-scim)) |

## Users and workspaces

*Available (WP-9.2).*

| Task | API | Rule |
|---|---|---|
| List and search | `GET /api/v1/admin/users?search=&status=&cursor=&limit=` | `status` is `active`, `deactivated` or `deleted`; without it every account not deleted |
| Create | `POST /api/v1/admin/users` with `{ email, displayName, password, isPlatformAdmin }`; `201` | The address counts as confirmed; a taken address is `user.email_taken` (409); the user gets a personal workspace |
| Deactivate, activate | `POST /api/v1/admin/users/{userId}/deactivate`, `…/activate` | A deactivated user cannot sign in, and their sessions end at once |
| Set a password | `POST /api/v1/admin/users/{userId}/password` with `{ newPassword }`; `204` | Every session of the user ends |
| Make or remove a platform administrator | `PUT`, `DELETE /api/v1/admin/users/{userId}/platform-admin` | A grant applies from the user's next sign-in; a removal ends their sessions at once |
| Reset two-step verification | `DELETE /api/v1/admin/users/{userId}/mfa`; `204` | For a user who lost every second factor and recovery code: removes the authenticator app, the passkeys and the recovery codes, and ends their sessions; they sign in with the password (or their provider) alone until they set one up again |
| Delete | `DELETE /api/v1/admin/users/{userId}`; `202` | As the user's own deletion: workspaces they own must be transferred or deleted first (`account.owns_workspaces`); a job removes their personal data |
| List workspaces | `GET /api/v1/admin/workspaces?search=&cursor=&limit=` | Searches names and owners' addresses |
| Delete a workspace | `DELETE /api/v1/admin/workspaces/{workspaceId}`; `202` | Not a personal one (`workspace.personal_fixed`), which goes with its account; a job removes its data |

The platform always keeps an active platform administrator: removing the role from, deactivating or deleting the last one is refused with `user.last_platform_admin` (409). Make another administrator first.

### Requiring two-step verification

*Available (WP-10.1).* Two-step verification is chosen per **workspace**, by its owner (the **Members** page; [Workspaces that require a second factor](workspaces-and-accounts.md#workspaces-that-require-a-second-factor)): once required, a member without a second factor is blocked from that workspace with `403 workspace.mfa_required` until they set one up, and so is an API key whose owner has none. Platform administration has no switch of its own: an administrator who wants every account to have a second factor requires it in the shared workspaces. A platform administrator's own account is protected the same way as any other, by setting up a second factor in the profile.

## Provisioning users and groups with SCIM

*Available (WP-10.1).* An identity provider — Microsoft Entra ID, Okta, OneLogin, JumpCloud, or any SCIM 2.0 client — can create, update, deactivate and delete accounts, and keep groups whose members hold workspace roles (FR-ID-007). Accounts it provisions have no password: people sign in through the same provider's single sign-on ([Signing in through another provider](workspaces-and-accounts.md#signing-in-through-another-provider)), which links to the account by its verified address.

### Setting it up

1. Configure the provider for single sign-on (`PrismRag:Identity:ExternalProviders:{id}`, see [configuration](../operate/configuration.md#identity-prismragidentity)), so that provisioned people can sign in.
2. In the admin console's **Provisioning** page, **Make a token**, named after the provider. Copy the **token** and the **SCIM address** at once: the token is shown this once, and only its hash is kept. (`POST /api/v1/admin/scim/tokens` with `{ name, expiresAt? }` answers both.)
3. In the provider, add an application with automatic provisioning (Entra ID: *Enterprise applications* → *New application* → *Provisioning*, mode *Automatic*; Okta: a SCIM 2.0 app integration with *HTTP Header* authentication):
   - **Tenant URL / SCIM base URL**: `https://<your address>/api/v1/scim/v2`
   - **Secret token / bearer token**: the token from step 2.
   - **Attribute mapping**: `userName` and `emails[type eq "work"].value` to the person's email address (the platform keys an account by its address: the primary or work address of `emails`, else `userName`), `displayName` (or `name.givenName` and `name.familyName`), `active`, `externalId`. Other attributes are accepted and ignored.
   - Test the connection, assign users and groups, and start provisioning.
4. Back in **Provisioning**, under **Groups**, map each provisioned group to a role (**viewer**, **editor** or **admin**) in one or more shared workspaces, and **Save roles** (`PUT /api/v1/admin/groups/{groupId}/roles` with `{ roles: [{ workspaceId, role }] }`).

A token can be revoked at any time (`DELETE /api/v1/admin/scim/tokens/{tokenId}`): the provider's next call with it is refused. Give a token an expiry with `expiresAt` when the provider's policy asks for rotation, and make the next one before it lapses.

### What the provider's changes do

| Provider's call | Effect |
|---|---|
| `POST /Users` | A new account without a password, its address counted as confirmed, with a personal workspace. An address another account has is `409 uniqueness`: the provider should find that account (`GET /Users?filter=userName eq "…"`) and update it instead, which takes it over |
| `PUT`, `PATCH /Users/{id}` | Changes the address (refused with `409 uniqueness` when another account has it), the name, the `externalId` and `userName` the provider keeps |
| `active: false` | Deactivates the account: it cannot sign in, and its sessions end at once. `active: true` activates it again. The last active platform administrator is not deactivated (`400 mutability`) |
| `DELETE /Users/{id}` | Deletes the account as an administrator would (the personal data is removed by a job); refused while the user owns shared workspaces (`409`) |
| `POST`, `PUT`, `PATCH /Groups`, `DELETE /Groups/{id}` | Creates, renames and changes the members of a group, or deletes it. Members are users by their SCIM `id` |
| A group's members or mapping change | Its members hold the mapped role in each mapped workspace at once: a user who was not a member becomes one with that role; a membership a group made follows the highest role among the user's groups and goes when no mapped group has the user any more. A member **added by hand** (by invitation, or the owner) is left as they are; changing a group-made member's role by hand takes the membership over from the groups |

### What is supported (RFC 7643, RFC 7644)

| Feature | Support |
|---|---|
| Resources | `/Users` (core User schema: `userName`, `name`, `displayName`, `emails`, `active`, `externalId`; `groups` read-only), `/Groups` (`displayName`, `externalId`, `members`) |
| Discovery | `/ServiceProviderConfig`, `/ResourceTypes`, `/Schemas` |
| Operations | `GET` (one, or a list), `POST`, `PUT`, `PATCH` (`add`, `replace`, `remove`, with or without a `path`, operation names in any case, Booleans also as strings, as Entra ID sends them), `DELETE` |
| Filtering | Comparisons joined by `and`: `eq`, `ne`, `co`, `sw`, `ew`, `pr`; strings compared without regard to case. Users by `id`, `userName`, `externalId`, `displayName`, `active`, `emails.value`; groups by `id`, `displayName`, `externalId`, `members.value`. Value filters `members[value eq "…"]` and `emails[type eq "work"].value`. `or`, `not`, parentheses and `gt`/`ge`/`lt`/`le` answer `400 invalidFilter` |
| Paging | `startIndex` (1-based) and `count` (default 100, at most 200); `totalResults`, `itemsPerPage` |
| Attributes | `excludedAttributes=members` on groups; other `attributes` and `excludedAttributes` are not applied |
| Not supported | Bulk, sorting, entity tags (`meta.version`), password changes, the enterprise user extension (accepted and ignored), `/Me` |
| Errors | SCIM error messages (`urn:ietf:params:scim:api:messages:2.0:Error`) with `status`, `scimType` and `detail`; media type `application/scim+json` |
| Authentication | `Authorization: Bearer <token>` with a provisioning token only; the token opens nothing else, and a session or an API key opens no SCIM route |

Every change is audited: `scim.user_create`, `scim.user_update`, `scim.user_delete`, `scim.group_create`, `scim.group_update`, `scim.group_delete`, and the console's `admin.scim_token_create`, `admin.scim_token_revoke`, `admin.group_roles_change`, `admin.user_mfa_reset`.

Groups belong to the platform, not to a workspace. They are the groups that the fine-grained permissions of WP-10.2 will also be able to grant roles on resources to.

## Runtime settings

*Available now.*

| Task | API | CLI |
|---|---|---|
| List every setting with its description, scope, default and platform value | `GET /api/v1/admin/settings` | `prismrag admin settings list`, `settings get <name>` |
| Change one | `PUT /api/v1/admin/settings/{name}` with `{ "value": <json> }`; `204` | `prismrag admin settings set <name> <value>` |
| Return one to its default | `DELETE /api/v1/admin/settings/{name}`; `204` | `prismrag admin settings reset <name>` |

The administration routes need a platform administrator's **session**: an API key does not carry the platform-administrator flag, so it is refused even when its owner is one. From a script, sign in with a cookie jar as shown in [Signing in from a script](workspaces-and-accounts.md#signing-in-from-a-script), then:

```bash
curl -s -c jar -b jar -X PUT -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"value": 1200}' https://rag.example.com/api/v1/admin/settings/ratelimit.management_per_minute
```

A change is validated (type and range), written, and seen by every host at once: each host caches settings and evicts the cache when any host changes one. Every change is audited as `setting.change`, and a reset as `setting.reset`. The list gives each setting its `group` (the part of its name before the first dot), its `type` (`integer`, `boolean`, `string` or `json`) and, for a setting of a few values, its `choices`.

Each setting has a **scope**: `platform` (one value for the installation), `workspace` (per workspace), or `both` (a workspace value wins over the platform's). The value read is the workspace's if set, else the platform's, else the default.

### Settings available now

| Name | Type | Default | Scope | Allowed | Governs |
|---|---|---|---|---|---|
| `logging.level` | string | empty | platform | empty, `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None` | The least severe level every host writes. Applied on every host within seconds (FR-ADM-003: within 10). Empty keeps the levels each host was configured with; a level configured for a category (such as `Logging:LogLevel:Microsoft.AspNetCore`) still applies to it |
| `identity.registration` | string | empty | platform | empty, `closed`, `open`, `invitation-only` | Who may register an account themselves. Empty keeps the start-up value, `PrismRag:Identity:Registration` (see [Workspaces and accounts](workspaces-and-accounts.md#configuration)) |
| `jobs.concurrency` | JSON | `{}` | platform | each queue by name, 1 to 256 | How many jobs of each queue every host that serves it runs at once, such as `{"ingestion": 4}`; a queue not named keeps its configured `PrismRag:Jobs:Queues:{queue}:Concurrency`. A host applies a change to the jobs it leases next |
| `ratelimit.authentication_per_minute` | integer | `10` | platform | 1 to 1,000,000 | Requests a minute per client address on the authentication routes |
| `ratelimit.management_per_minute` | integer | `600` | platform | 1 to 1,000,000 | Requests a minute per credential on the management API |
| `ratelimit.public_embed_per_minute` | integer | `30` | platform | 1 to 1,000,000 | Requests a minute per embed token and client address on the public embed routes |
| `ratelimit.webhook_per_minute` | integer | `120` | platform | 1 to 1,000,000 | Requests a minute per client address and webhook on the agent webhooks |
| `requests.management_body_bytes` | integer | `1048576` (1 MiB) | platform | 1 KiB to 100 MiB | Largest request body of the management API |

Modules add settings of their own (the sandbox provider, the retention of ingestion logs, the telemetry content opt-in, synonyms); the console lists every one. Default quotas join the catalogue with the quotas themselves (WP-9.3). Feature flags are not in it yet: no feature can be switched on or off at run time so far.

## Audit log

*Available now.* Only platform administrators can read it today; workspace Owners and Admins will see their workspace's part (role matrix: "View usage and audit log").

### What is recorded

Each record holds: `sequence` (its place in the log), `at`, `action`, `outcome` (`success` or `failure`), `workspace`, `actor`, `targetKind`, `targetId`, `sourceAddress`, `details` (never a secret) and `hash`.

Actions recorded today:

| Area | Actions |
|---|---|
| Authentication | `auth.sign_in`, `auth.sign_out`, `auth.password_reset`, `auth.password_change`, `auth.bootstrap` |
| Workspaces | `workspace.create`, `workspace.rename`, `workspace.delete`, `workspace.transfer`, `workspace.member_leave`, `workspace.member_role_change`, `workspace.member_remove`, `workspace.member_invite`, `workspace.invitation_revoke`, `workspace.invitation_accept`, `workspace.invitation_decline` |
| API keys | `api_key.create`, `api_key.revoke` |
| Settings | `setting.change` |

Every later feature marks its security-relevant routes as audited (FR-ID-040 names sharing changes and deletions among them).

### Reading, exporting and verifying

| Task | API |
|---|---|
| List, newest first | `GET /api/v1/admin/audit?action=&workspace=&from=&to=&before=&limit=` |
| Export as JSON lines (`application/x-ndjson`) | `GET /api/v1/admin/audit/export?action=&workspace=&from=&to=` |
| Verify the hash chain | `GET /api/v1/admin/audit/verify` |

- Filters: `action` (exact name), `workspace` (id), `from` and `to` (RFC 3339 times).
- Paging: `limit` (default 50, at most 200) and `before`, the `sequence` of the last record you have; the next page holds older records.
- The export streams every matching record, so it suits large ranges.
- Verification walks the chain from the start and answers `{ "checked", "intact", "firstBroken" }`. `intact: false` means a record was changed or removed; `firstBroken` is the first sequence whose hash does not hold.

```bash
curl -s -c jar -b jar \
  "https://rag.example.com/api/v1/admin/audit/export?from=2026-11-01T00:00:00Z" > audit.ndjson
```

The console's **Audit log** page lists the records with these filters and links to the export of the filtered range (FR-ADM-008). Actions of the console are audited as `admin.user_create`, `admin.user_activate`, `admin.user_deactivate`, `admin.user_password_reset`, `admin.platform_admin_grant`, `admin.platform_admin_revoke`, `admin.user_delete`, `admin.workspace_delete`, `setting.reset`, `job.redrive` and `job.discard`.

## System information and plugins

*Available now.* `GET /api/v1/system/info` (no sign-in needed; the web client reads it before sign-in) and `prismrag admin status` report (the command adds the system status below for a platform administrator):

| Field | Meaning |
|---|---|
| `product`, `version` | `Prism-RAG` and the build version |
| `environment` | Such as `Development` or `Production` |
| `roles` | The roles this host runs |
| `plugins` | Each plugin: `id`, `displayName`, `version`, `status` (`enabled` or `disabled`), `implements` (the ports), `health` (`healthy`, `degraded`, `unhealthy`, or absent) |
| `telemetry` | `exporting` (true when an OTLP endpoint is configured) and the `serviceName` the host's telemetry appears under |

This is the summary of the host that answered.

## System status

*Available (WP-9.2).* `GET /api/v1/admin/status` (the console's **System status** page) answers:

| Part | What it holds |
|---|---|
| `state` | The worst of what follows: `healthy`; `degraded` when a dependency is degraded, a host is missing, a queue cannot be read or a provider's circuit is not closed; `unhealthy` when a dependency is unhealthy |
| `dependencies` | The database (a query), and the provider of every infrastructure port the deployment selected (search store, object storage, queue, event bus, leases, secret store, sandbox, workflow host, cache…) with the plugin that serves it and what its health checks say now, each within five seconds; `unknown` for a provider without a health check |
| `hosts` | Every host heard from in the last day: its id (machine and process), kind, roles, version, start, last heartbeat and the queues it serves with their concurrency; `missing` once it has been silent for more than 30 seconds. A stopped worker shows as missing within 30 seconds (FR-ADM-002) |
| `queues` | Every queue a host heard from in the last day serves, running or missing, so that the jobs of a queue whose workers have all stopped still show: ready (its depth), running, delayed, dead-lettered, and how long the oldest ready job has waited (its age) |
| `active` | The jobs workers hold, and the runs that have not ended, by kind and state (`queued`, `running`, `suspended`) |
| `providers` | The model provider instances whose circuit changed state on the answering host |

## Plugin inventory

*Available (WP-9.2).* `GET /api/v1/admin/plugins` lists every plugin present in the answering host, loaded or not: `id`, `displayName`, `version`, `contractVersion`, `kind` (`infrastructure` or `catalogue`), `origin`, `stability`, `license`, `status`, `implements` (its capabilities), `providers` (each infrastructure provider it registered, and whether the deployment selected it), its last `health` with `healthDescription` and `healthCheckedAt`, and `configuration`: `valid`, `invalid` or `none` for a plugin without settings. An invalid one lists its `configurationErrors`, each naming the setting, as the host's start would report them, so that a plugin present but misconfigured shows why before anyone enables it (FR-ADM-005).

## Dead-lettered jobs

*Available (WP-9.2).* A job that failed its last attempt is set aside with its error (NFR-AVAIL-009).

| Task | API |
|---|---|
| List, newest first | `GET /api/v1/admin/jobs/dead-letters?queue=&after=&limit=`: `{ supported, items, nextCursor }`; each item has its `queue`, `jobType`, `jobId`, `workspace`, `attempts`, `error`, `payloadSummary` (its routing values without the trace context, shortened to 500 characters) and `payloadUnreadable` |
| Re-drive | `POST /api/v1/admin/jobs/dead-letters/{deadLetterId}/redrive`; `204`. The job goes back on its queue with its attempts reset and leaves the dead letters in one step, so a second re-drive answers `job.dead_letter_not_found` (404) |
| Discard | `DELETE /api/v1/admin/jobs/dead-letters/{deadLetterId}`; `204` |

`supported` is false for a queue provider that keeps no dead letters the console can reach; `queue.postgres` and the broker plugins, which keep their jobs in its tables, keep them. Fix the cause before re-driving: a job that fails again is set aside again.

A job whose stored payload is not a job envelope (written by hand, or by a release that wrote another form) can never run. The queue sets it aside the first time a worker leases it, with an error that starts "The job's payload is not a job envelope", and the list shows it with `payloadUnreadable: true`, `payloadSummary` `unreadable payload` and the queue, job type, job id and workspace kept beside the payload; the console offers only to discard it. One such letter never fails the list.

## Health

*Available now.* Every host serves:

| Path | Answers |
|---|---|
| `/health/live` | Whether the process runs |
| `/health/ready` | `200` only when every health check of the host passes, the plugin registry's included. As designed (design 07 §7.4), it aggregates the required dependencies of the host's roles (database, search store, blob store, queue), and a degraded optional dependency, such as a model provider, is reported without failing readiness |

These are for orchestrators and load balancers; see [Monitoring and health](../operate/monitoring-and-health.md).

## Usage, quotas, retention and export

*Available now (WP-2.7 and WP-9.3, awaiting review).* A workspace's Owners and Admins see its usage, quotas and retention and export it (role matrix: "View usage and audit log; set retention; export the workspace"); a platform administrator sets every workspace's quotas and checks that deletions removed what they derived.

### Usage

**Settings → Usage** in the web client, `GET /api/v1/workspaces/{workspaceId}/usage?from=&to=&feature=&model=` and its CSV at `…/usage/export` (FR-ADM-006) report, by day, feature, model and user: model calls and failures, tokens sent, received, cached and spent reasoning, and the documents uploaded to datasets, the pages parsed and the bytes uploaded. Model calls are metered by the gateway; uploads and parsed pages reach the same usage store as records of their own kinds (`document-upload`, `document-pages`), so the totals of a report reconcile with what was recorded. A period is a year at most; the events are kept 13 months and a daily roll-up beyond. The CSV header is `day,feature,provider,instance,model,user_id,calls,failures,input_tokens,output_tokens,cached_tokens,reasoning_tokens,duration_ms,documents,pages,storage_bytes`.

### Quotas

A workspace has five quotas (FR-ADM-007). Each has a **hard limit**, at which new work is refused with `429 quota.exceeded`, and a **soft limit**, at which the workspace is warned once (the integration event `platform.quota_warning`, once a month for a monthly quota, and again for a quota of state after it fell back below the limit).

| Quota | Counted | Checked when |
|---|---|---|
| `storage` | The bytes of the content the workspace keeps, each distinct content once | An upload of documents or files, an import from an address, a resumable upload: the request's declared length must fit |
| `documents` | The documents of its datasets | An upload |
| `pagesPerMonth` | Pages parsed in the calendar month (UTC) | An ingestion run starts (by hand or after an upload; an upload's automatic parse that the quota refuses leaves the documents waiting to be parsed) |
| `tokensPerMonth` | Model tokens sent and received in the calendar month | A chat completion starts, and an agent or workflow run starts |
| `concurrentRuns` | Runs queued or running, child runs not counted | An agent or workflow run starts |

A workspace's limits are its own when a platform administrator set them, else the platform's defaults, the runtime settings `quota.default_storage_bytes`, `quota.default_documents`, `quota.default_pages_per_month`, `quota.default_tokens_per_month` and `quota.default_concurrent_runs` (0, no limit, by default). A soft limit not set is `quota.soft_warning_percent` (80) of the hard one. Counters of a month start again on the first day of the next. Work already admitted finishes: a completion that starts just under the limit may pass it.

| Task | Web client | API |
|---|---|---|
| See a workspace's quotas | Settings → Usage | `GET /api/v1/workspaces/{workspaceId}/quotas` |
| See or set any workspace's (platform administrator) | Administration → Quotas | `GET /api/v1/admin/quotas/{workspace}`; `PUT /api/v1/admin/quotas/{workspace}/{kind}` with `{ "softLimit", "hardLimit" }` (both `null` go back to the defaults); audited as `quota.change` |

### Retention

Each kind of record is kept for a period, a runtime setting a workspace may override where it says so (FR-ADM-012; design document 02, section 11). A pass of the retention job on the `scheduler` role, every hour, removes what is older than each workspace's period.

| Category | Setting | Default | A workspace may override | What goes |
|---|---|---|---|---|
| `conversations` | `retention.conversations_days` | `0` (kept for ever) | yes | Conversations and agent sessions whose last message is older, with their messages |
| `runHistory` | `retention.run_history_days` | `90` | yes | Finished agent runs, with their events and trace |
| `logs` | `ingestion.log_retention_days` | `30` | yes | The messages of ingestion runs (FR-DS-014), removed by the ingestion log's own job |
| `audit` | `retention.audit_months` | `24` | no | Whole months of the audit log, its partitions dropped; `0` keeps it whole. Export the audit log first if it must be kept elsewhere |
| `temporaryBlobs` | `retention.temporary_blob_hours` | `24` | yes | Upload parts, staging copies and exports under the workspace's temporary prefix |
| `softDeleted` | `retention.soft_deleted_days` | `7` | yes | Deleted assistants (with their conversations), agents (with their versions, sessions, webhooks and schedules) and agent sessions |

**Settings → Data** shows the periods in effect; `GET /api/v1/workspaces/{workspaceId}/retention` lists them and `PUT …/retention/{category}` with `{ "value": n }` sets the workspace's own (`null` goes back to the platform's), audited as `retention.change`. The platform's values are set with `PUT /api/v1/admin/settings/{name}`.

### Exporting a workspace

An Owner or Admin exports the workspace's configuration and content (NFR-PRIV-004) from **Settings → Data**, or with `POST /api/v1/workspaces/{workspaceId}/exports` (`202`, audited as `workspace.export`). The export runs as an operation on the ingestion workers; `GET …/exports/{exportId}` follows it and, once it has succeeded, gives `downloadPath` and `expiresAt`. `GET …/exports/{exportId}/download` answers the ZIP archive until then (24 hours by default, `PrismRag:Platform:Export:DownloadLifetime`), and `404 export.expired` after. The archive holds every member's resources of the workspace, which is why only Owners and Admins export it, and no secret: provider keys and tool credentials are named where a definition uses them, never written.

| Path in the archive | Holds |
|---|---|
| `manifest.json` | `format` (`prismrag.workspace-export`), `version` (1), `workspace`, `exportedAt`, and the items of each section |
| `datasets/datasets.json` | Each dataset and its settings, as `GET /api/v1/datasets/{id}` answers it |
| `datasets/{datasetId}/documents.json` | The dataset's documents |
| `datasets/{datasetId}/documents/{documentId}/{name}` | Each original file |
| `datasets/{datasetId}/chunks/{documentId}.jsonl` | The chunks of the document's active generation, one JSON object a line, without vectors |
| `assistants/assistants.json` | The assistants and their settings |
| `conversations/{conversationId}.json` | A conversation and its messages |
| `agents/{agentId}.json` | An agent's export document (FR-AGT-005) |
| `pipelines/{pipelineId}.json` | A pipeline's export document (FR-ING-032) |

### Checking a deletion

Deleting a document, a dataset or a workspace removes what was derived from it (NFR-PRIV-003): its chunks and their vectors, its parsed form, images and stage results, the vectors and enrichment answers first cached from its text, and, for a workspace, every row, index record, message, memory and blob. A platform administrator checks that nothing remains with `GET /api/v1/admin/deletion-check?kind={document|dataset|workspace}&id=&workspace=&dataset=` (a document may name its dataset, where its index records were): the answer lists what was looked in (`database`, `blobs`, and each module's probe) and every **remnant**, with where it is and how many; `complete` is true when there is none. The usage records, operations, webhook deliveries, the ingestion log and the pipelines' run records keep a deleted document's id, without its content, for their own retention, and are not counted; so do the audit log and the message queues. Quota counters stop when a workspace's deletion is requested, and the hourly retention pass removes any counter or limit a deleted workspace was left with. The content's blob goes once nothing refers to it, after the blob collector's grace period of 24 hours.

## The CLI

*Available (WP-9.4, awaiting review).* The `prismrag admin` commands over the routes of this page, for a platform administrator's profile signed in with a password (a session: an API key is refused by the administration routes). Each takes `--output json`; one that deletes, discards or rotates asks first, and needs `--yes` when nobody is at the terminal.

| Command | Does |
|---|---|
| `prismrag admin status` | The system information; for a platform administrator also the state, the dependencies, the hosts and the queues of the system status |
| `prismrag admin users list [--search] [--status]`, `create --email --display-name --password-stdin [--platform-admin]`, `activate`, `deactivate`, `grant-admin`, `revoke-admin`, `delete <user> [--yes]` | Users and workspaces above; a user is named by its id or address |
| `prismrag admin workspaces list [--search]`, `delete <workspace> [--yes]` | Every workspace of the deployment |
| `prismrag admin settings list`, `get <name>`, `set <name> <value>`, `reset <name>` | The runtime settings; a value that reads as a number or `true`/`false` is sent as one |
| `prismrag admin plugins list` | The plugin inventory |
| `prismrag admin jobs list [--queue]`, `redrive <id>`, `discard <id> [--yes]` | The dead-lettered jobs |
| `prismrag admin secrets rotate [--yes]` | Rotates the keys of the secret store over `POST /api/v1/admin/secrets/rotate` (`204`, audited as `secrets.rotate`): a new key is active at once, the older ones are retired, and every stored secret is encrypted again with the new one. Back up the key ring afterwards ([Backup and restore](../operate/backup-and-restore.md)) |
| `prismrag admin diagnostics [--out <zip>] [--directory <host-folder>]` | A bundle for support: the system information, status, plugins, runtime settings and dead letters (the recent errors), the CLI's version, and with `--directory` the configuration a host in that folder reads, secrets masked. A part the profile may not read records why |
| `prismrag admin search …`, `storage migrate`, `models install\|list\|verify`, `config explain`, `migrate`, `bootstrap`, `compose init` | As described in their sections and in [Database and migrations](../operate/database-and-migrations.md) |

## Configuration and migrations from the CLI

*Available now.* Run on the machine where a host runs:

- `prismrag admin config explain [--directory <folder>] [--environment <name>]` prints every setting a host started in that folder would read, layered from its `appsettings` files and environment, where each comes from, with secrets masked.
- `prismrag admin migrate [--dry-run]` runs the migrator and reports each module's schema. Schema migration is a separate, explicit step: hosts refuse to start against a schema newer than they understand. See [Database and migrations](../operate/database-and-migrations.md).

## Per-workspace trace export

*Available (WP-9.8, awaiting review), through the API.* A workspace's owners and admins register the workspace's own OTLP endpoint (FR-ADM-009), for a team that follows its model calls in an LLM-observability product. Every generative-AI span of the workspace (model calls, agent and workflow invocations) is then sent there too, with the headers given, which are kept as secrets of the workspace and never shown again; no other workspace's span is sent, and an endpoint that is down never holds up a request.

| Request | Does |
|---|---|
| `PUT /api/v1/workspaces/{workspaceId}/trace-export` | `{ "endpoint": "https://…", "headers": { "Authorization": "…" } }`: an `https` OTLP base address (`/v1/traces` is added) or the full address of its traces; OTLP over HTTP with protobuf |
| `GET /api/v1/workspaces/{workspaceId}/trace-export` | The endpoint, and the headers' names with masked values |
| `POST /api/v1/workspaces/{workspaceId}/trace-export/test` | Whether the endpoint accepts an empty export with the headers |
| `DELETE /api/v1/workspaces/{workspaceId}/trace-export` | Stops the export |

The request names the workspace in the `X-Workspace-Id` header too. Prompts and completions are in those spans only under the content policy. See [Telemetry](../operate/telemetry.md#per-workspace-trace-export).

## Designed, not yet built

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| **Search store maintenance** (design 03 §13.1) | Available (WP-5.13): `prismrag admin search migrate --target qdrant`, `verify --target qdrant [--samples n]` and `rebuild [--dataset id]`, each with `--wait` to follow its operation; see [Database and migrations](../operate/database-and-migrations.md#move-the-search-store-to-qdrant) | WP-5.13 (R2) |
| **Backup, restore and upgrades** (FR-ADM-010, 011) | Documented and exercised procedures; zero-downtime upgrade within a minor version | Available (WP-9.12, R3): [Backup and restore](../operate/backup-and-restore.md), [Upgrade](../deploy/upgrade.md) |
| **Interface languages** (FR-ADM-013) | English, German, French, Spanish and Arabic (right to left), chosen in each person's profile; error titles and emails follow the request's language | Available (WP-9.11, R3; the translations await a native speaker's review): [Accessibility and languages](../reference/accessibility.md) |

## Reference

### Administration routes available now

Every route under `/api/v1/admin` (the users and workspaces, the status, plugins and dead letters above, and the sandbox of [Tools, MCP and sandbox](tools-mcp-and-sandbox.md)) requires a platform administrator's session. Of the routes below, all but the last two require a platform administrator's session; anyone else, and any API key, is refused.

| Route | Answers |
|---|---|
| `GET /api/v1/admin/settings` | `[{ name, description, scope, default, value, group, type, choices }]`; `default` and `value` are JSON text, `value` only when set for the platform |
| `DELETE /api/v1/admin/settings/{name}` | `204`; `setting.unknown` (404) |
| `PUT /api/v1/admin/settings/{name}` | `204`; `setting.unknown` (404), `setting.invalid` (400, with a field message), `setting.wrong_scope` (400) |
| `GET /api/v1/admin/audit` | `[AuditEventResponse]` |
| `GET /api/v1/admin/audit/export` | JSON lines |
| `GET /api/v1/admin/audit/verify` | `{ checked, intact, firstBroken }` |
| `GET /api/v1/admin/quotas/{workspace}` | `WorkspaceQuotasResponse` |
| `PUT /api/v1/admin/quotas/{workspace}/{kind}` | `WorkspaceQuotasResponse`; `quota.unknown_kind` (404), `quota.invalid` (400) |
| `GET /api/v1/admin/deletion-check?kind=&id=&workspace=&dataset=` | `DeletionReportResponse`; `deletion.invalid_target` (400) |
| `POST /api/v1/admin/secrets/rotate` | `204`: the secret store's keys rotated and every stored secret encrypted again (WP-9.4) |
| `GET /api/v1/system/info` | System information (anonymous) |
| `GET /api/v1/system/providers` | `[{ instance, state, since }]`: each model provider instance whose circuit has changed state in this host, with `closed`, `open` or `half-open` |
| `GET /api/v1/operations/{operationId}` | An operation of the current workspace (any member); `operation.not_found` (404) |

### Where the audit log and settings live

Tables `audit_events` (append-only, hash-chained; the hash is taken of the time cut to the microsecond, as PostgreSQL stores it), `platform_settings`, `workspace_settings` and `host_heartbeats`, in the Platform module's schema; the dead letters in `job_dead_letters` of the `queue.postgres` plugin. See [Domain and data](../architecture/domain-and-data.md).

## Related

- [Workspaces and accounts](workspaces-and-accounts.md) · [APIs, SDKs and the CLI](apis-sdks-and-cli.md) · [Operating Prism-RAG](../operate/README.md) · [Configuration](../operate/configuration.md) · [Monitoring and health](../operate/monitoring-and-health.md)
- Requirements: [FR-ADM](../../../product/02-functional-requirements.md#21-administration-and-operations-fr-adm), [FR-ID-040](../../../product/02-functional-requirements.md#1-identity-and-workspaces-fr-id)
- Design: [operations interface](../../../design/07-api-security-operations.md#11-operations-interface), [configuration](../../../design/07-api-security-operations.md#8-configuration), [health](../../../design/07-api-security-operations.md#74-health)
- Work packages: WP-1.11 in [Phase 1](../../../implementation/02-phase-1-platform-core.md); WP-9.2, 9.3, 9.8 in [Phase 9](../../../implementation/10-phase-9-general-availability.md)
- Code: [Platform module](../../src/Modules/Platform/), the users' administration in the [Identity module](../../src/Modules/Identity/), the [admin console](../../src/Web/prismrag-web/src/features/admin/)
