# WP-3.2 — The reviewed list of the PostgreSQL stores' statements

**Date:** 2026-12-23 · **Where:** `products/Prism-Agents/src/Prism.Agents.Stores.PostgreSql` · **Linked from:** [STATUS.md](../STATUS.md), section 3

Every statement a store sends, the index it reaches its rows through, and its round trips. A store reaches the database only through `TenantSession` (`Internal/TenantSession.cs`), which puts `CALL prism_agents.enter_session(tenant, scope)` at the head of every batch, so the tenant's setting and the statements travel in one round trip and one transaction. Every statement also names the tenant in its `WHERE` clause or its arguments, with row-level security as the second layer. The writes T0 to T5 of design 02, section 6 are functions of the schema (`Migrations/V0001__baseline.sql`), run with the caller's rights. `RunReaderTests` (tests/Prism.Agents.Stores.PostgreSql.Tests) asks the server for its plan of the list statements on a table of 45,000 runs; `StepRoundTripTests` counts the round trips of a step. A change to a statement changes this list in the same change.

## Runs (`PostgreSqlRunStore`)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `CreateAsync` (T0) | `prism_agents.create_run(…)`, then the run by its id or key | `runs_pkey`, `runs_idempotency`; with a limit, a count of the tenant's pending and running top-level runs through `runs_status`, under a transaction advisory lock of the tenant; `sessions_pkey` | 1 |
| `CreateAsync` of a child with `ExpectedTreeVersion` (WP-7.1) | `CALL prism_agents.advance_tree($1, $2, $3, $4)` before `create_run`, in the same batch and transaction: the root's `tree_version` moves on only at the expected version, else `PA413` and nothing is created (`TreeChanged`); a child that exists passes | `runs_pkey` (the child, then the root's row, locked by the update) | 1 (the same batch) |
| `CreateAsync` with `ExclusiveSession` (the integration pass of 2026-12-24) | `CALL prism_agents.claim_session($1, $2, $3, $4)` first in the same batch and transaction (`V0006__session_claim.sql`): a transaction advisory lock of the tenant's session (two keys, apart from the migration runner's one), then a run of the session other than this one that has not ended raises `PA423` and nothing is created (`SessionBusy`); a run that exists by its id or key passes. After `PA423`, the holder is read in a transaction of its own: `… WHERE tenant_id = $1 AND session_id = $2 AND id <> $3 AND status NOT IN (terminal) ORDER BY created_at, id LIMIT 1` | `runs_pkey`, `runs_idempotency`, `runs_session` | 1 (the same batch); 2 when refused |
| `GetAsync` | `SELECT … FROM runs WHERE tenant_id = $1 AND id = $2` | `runs_pkey` | 1 |
| `FindByIdempotencyKeyAsync` | `… WHERE tenant_id = $1 AND idempotency_key = $2` | `runs_idempotency` | 1 |
| `ListAsync` | `… WHERE tenant_id = $1 [AND session_id \| status \| root_run_id \| agent_name = …] [AND created_at >= / < …] [AND (created_at, id) < cursor] ORDER BY created_at DESC, id DESC LIMIT n + 1` | `runs_created`; by session `runs_session`, by status `runs_status` (a pending run no host holds yet may be found through `runs_unhosted`), by agent `runs_agent`, by tree `runs_root` (WP-7.1: a tree is at most `MaxAgents` runs) | 1 |
| `SetHostReferenceAsync` | `UPDATE runs SET host_ref … WHERE tenant_id AND id` | `runs_pkey` | 1 |
| `ProjectAsync` | `UPDATE runs … WHERE tenant_id AND id AND projected_sequence < $5 AND status NOT IN (terminal)`, with whether the run exists, in one statement | `runs_pkey` | 1 |
| `DeleteAsync` | `DELETE FROM files WHERE tenant_id AND run_id`; `DELETE FROM runs WHERE tenant_id AND id` (its steps, calls and context items by their keys) | `files_run`, `runs_pkey` | 1 |

## The step journal (`PostgreSqlStepJournal`)

Each write locks the run's row (`prism_agents.lock_run`, `FOR NO KEY UPDATE` through `runs_pkey`), so that the writes of one run are serial and other runs are not touched.

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `ReadAsync` | The run, the step and its calls: three statements in one batch | `runs_pkey`, `run_steps_pkey`, `run_tool_calls_pkey` | 1 |
| `RecordResponseAsync` (T1) | `prism_agents.record_response(…)`: the step and its calls. With a redactor (WP-3.9), in the same batch: `UPDATE run_steps SET response_redacted … WHERE tenant_id AND run_id AND step_index AND state = 'responded' AND response = $exact`, and `UPDATE run_tool_calls … FROM unnest(…) WHERE … AND call_id AND arguments = $exact` | `run_steps_pkey`, `run_tool_calls_pkey` | 1 |
| `RecordDecisionsAsync` (T2) | `prism_agents.record_decisions(…)`. With a redactor and an edit, in the same batch: `UPDATE run_tool_calls SET effective_arguments_redacted … WHERE … AND effective_arguments = $exact` | `run_tool_calls_pkey` | 1 |
| `MarkCallStartedAsync` (T3) | `prism_agents.mark_call_started(…)` | `run_tool_calls_pkey` | 1 |
| `RecordResultAsync` (T4) | `prism_agents.record_result(…)`, which appends the audit record in the same transaction | `run_tool_calls_pkey`; `audit_heads_pkey` (locked), the insert into `audit_records` | 1 |
| `CommitStepAsync` (T5) | `prism_agents.commit_step(…)`: the step, the session's next sequence and state, the messages, the run's counters and end. With a redactor, in the same batch: `UPDATE run_steps SET response = response_redacted …` and `UPDATE run_tool_calls SET arguments = coalesce(arguments_redacted, arguments), …` where the step is committed (WP-3.9). When the commit changes the session's state, a read of the run's session before it, for the state's binding | `runs_pkey`, `run_steps_pkey`, `run_tool_calls_pkey` (no open call), `sessions_pkey`, `session_messages_pkey` and `session_messages_step` | 1; 2 when the state changes |

## Sessions (`PostgreSqlSessionStore`)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `GetOrCreateAsync` | `INSERT … ON CONFLICT DO NOTHING`, then the session | `sessions_pkey` | 1 |
| `GetAsync` | `… WHERE tenant_id AND id` | `sessions_pkey` | 1 |
| `AppendAsync` | `prism_agents.append_messages(…)`: `UPDATE sessions … WHERE next_seq = $expected`, then the messages | `sessions_pkey`, `session_messages_pkey` | 1 |
| `ReadMessagesAsync` | `… WHERE tenant_id AND session_id AND seq >= $3 [AND seq < $4] ORDER BY seq` | `session_messages_pkey` | 1 |
| `ListAsync` | `… WHERE tenant_id [AND user_id] [AND (created_at, id) < cursor] ORDER BY created_at DESC, id DESC LIMIT n + 1` | `sessions_created`, by user `sessions_user` | 1 |
| `DeleteAsync` | The files of the session and of its runs; the session (its messages and runs by their keys) | `files_session`, `runs_session`, `sessions_pkey` | 1 |

## Tenants (`PostgreSqlTenantStore`)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `GetAsync`, `CreateAsync` | `SELECT`, and `INSERT … ON CONFLICT DO NOTHING` then `SELECT` | `tenants_pkey` | 1 |
| `WriteSettingsAsync` | `prism_agents.write_settings(…)`: `UPDATE tenants … WHERE settings_version = $expected`, then the version | `tenants_pkey`, `tenant_settings_pkey` | 1 |
| `ReadSettingsAsync` | The version asked for, or the tenant's current one | `tenant_settings_pkey`, `tenants_pkey` | 1 |
| `SetStatusAsync`, `WriteQuotaAsync`, `ReadQuotasAsync` | `UPDATE tenants`; `INSERT … ON CONFLICT DO UPDATE` of `tenant_quotas`; its `SELECT` | `tenants_pkey`, `tenant_quotas_pkey` | 1 |

## Audit (`PostgreSqlAuditStore`)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `AppendAsync` | `prism_agents.append_audit(…)`: lock the head, hash, insert, move the head | `audit_heads_pkey`, the month's partition of `audit_records` | 1 |
| `ReadAsync`, `VerifyAsync` | `… WHERE tenant_id AND sequence >= $2 [AND sequence <= $3] ORDER BY sequence` (verification reads from the record before the range) | `audit_records_sequence` | 1 |

## Files (`PostgreSqlFileStore`)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `WriteAsync` | A file of a run, or under a tenant limit (WP-6.4): first `SELECT coalesce(sum(size_bytes), 0) FROM files WHERE tenant_id AND run_id` (or the tenant's total with the run's as a filter). A file of one chunk: its row, complete, and its chunk in one batch. A larger one: its row as `writing` with the first chunk, one batch a chunk, and `UPDATE … SET state = 'complete'`; a write that fails, is cancelled or passes a limit deletes its row (its chunks by their key) | `files_run` (the tenant's total: a scan of the tenant's rows of `files`), `files_pkey`, `file_chunks_pkey` | 1, or 2 + one per chunk after the first; one more for the count |
| `GetAsync`, `OpenReadAsync` | The row of a complete file; then one chunk a read, the number of chunks following from the size (WP-6.4) | `files_pkey`, `file_chunks_pkey` | 1, then 1 per chunk |
| `ListAsync` | `… WHERE tenant_id AND state = 'complete' [AND run_id \| session_id] [AND cursor] ORDER BY created_at DESC, id DESC` | `files_created`, `files_run`, `files_session` | 1 |
| `DeleteAsync` | `DELETE FROM files WHERE tenant_id AND id` (its chunks by their key) | `files_pkey` | 1 |

## Content rekey (`ContentRekeyService`, WP-3.9)

| Operation | Statement | Reached through | Round trips |
|---|---|---|---|
| `RekeyBatchAsync` | For one table in turn (`sessions`, `session_messages`, `runs`, `run_steps`, `run_tool_calls`, `file_chunks`): `SELECT key, content columns FROM … WHERE tenant_id = $1 [AND (key) > cursor] ORDER BY key LIMIT n`; then, in one batch, `UPDATE … SET column = $new WHERE tenant_id AND key AND column = $old` for each value not under the current key | each table's primary key | 1, and 1 when a value is rewritten |

## No tenant, or every tenant

| Store | Statement | Session | Reached through |
|---|---|---|---|
| `PostgreSqlAgentVersionStore` | `INSERT … ON CONFLICT (agent_name, version) DO UPDATE SET last_seen_at = greatest(…)`; by name and version; by name | No tenant and no scope: every tenant-owned table shows it nothing. The shared database | `agent_versions_pkey` |
| `PostgreSqlManagementReader` | Runs across tenants by `(created_at, tenant_id, id)`, with tenant, status and agent filters; tenants by `(created_at, tenant_id)`. Every database the resolver names, merged | Scope `management`: the select policies admit it, no write policy does | `runs_created` by tenant, else a scan of `runs` (an operator's read) |
