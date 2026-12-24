# Runbook

This page lists the signals worth an alert in a deployment of Prism-Agents, and what to do when each fires. The metric and attribute names
are in [telemetry](telemetry.md); the health checks in [health](health.md); each error code in [the error codes](../reference/error-codes.md).
Thresholds depend on your traffic: start with the suggestions here and tune them to your baseline.

For every incident, a run's own timeline is the quickest way in:

```text
prism-agents trace <run id> --tenant <tenant> --host ./MyHost.dll --operator <your name>
```

It prints the run's steps, model calls, tool calls and cost from the stores, and with `--content` (and `runs.read_content`) the
reconstructed request of a step. Spans and log records carry `prism.run.id` and `prism.tenant.id`, so the same run can be found in your
tracing and logging back ends.

No log, event, journal row, audit record, export or cassette holds a credential. A memory dump of a running process can: a credential is in
memory while a connection uses it. Treat a process dump (`dotnet-dump`, a crash dump of the container) as a secret, keep it where your
secrets are kept, and delete it when the incident is closed.

## An instance is not ready

**Signal.** `/health/ready` is not 200: `prism-agents-stores` or `prism-agents-run-host` is unhealthy.

1. Read the check's description in the health response: it names the kind of failure, never a secret.
2. Stores: check the database is up and reachable from the instance, the connection's TLS settings, and that the schema was migrated for
   this build (an instance refuses a schema it does not support; see [upgrade](upgrade.md)). Check the store duration below.
3. Run host: on a worker, the dispatcher is not running; read the instance's log from its start. Restart the instance if the database is
   healthy.
4. While an instance is not ready the load balancer sends it nothing, and other instances take its runs.

## A health check is degraded

**Signal.** An optional check (`prism-agents-sandbox`, `prism-agents-mcp`) or `prism-agents-tenant-deletions` reports degraded. The instance
keeps serving.

- **Sandbox.** Code tools are unavailable until it recovers. See [sandbox executions fail](#sandbox-executions-fail).
- **MCP.** The check names the server whose last connection failed. Check the server, its credential, and that its host is on
  `Prism:Agents:Tools:McpServerHosts` and reachable through the outbound guard. Its tools are unavailable to agents meanwhile.
- **Tenant deletions.** See [a tenant deletion is overdue](#a-tenant-deletion-is-overdue).

## Runs fail

**Signal.** `prism.agents.run.ended` with `prism.run.status` = `failed` rises above its usual share. Group by `prism.error.code`.

| Code family | Usual cause | Action |
|---|---|---|
| `model.*`, `gateway.unavailable` | The model provider or Prism Gateway | Check Prism Gateway's health and the provider's status; `model.rate_limited` means raising the provider's limits or lowering concurrency |
| `tool.failed`, `tool.*` | A tool or its service | Check `prism.agents.tool.calls` by `prism.tool.outcome` and the tool's own service |
| `host.retries_exhausted`, `store.unavailable` | The database or the run host | Check the stores' health and duration |
| `sandbox.*` | The sandbox | See below |
| `checkpoint.*`, `agent.version_unavailable` | An upgrade | See [upgrade](upgrade.md): a run needs a build that holds its agent version |

## Quota refusals rise

**Signal.** `prism.agents.quota.refusals` rises, or `prism.agents.quota.warnings` (an admission at the warning share of a tenant's limit).

1. With `Prism:Agents:Telemetry:MetricsByTenant` on, find the tenant; otherwise read the log records of the refusals (`quota.exceeded`).
2. A tenant at its limit is working as configured. If its limit is too low, raise it within the deployment's ceiling
   (`Prism:Agents:Quotas:MaxConcurrentRuns`), or raise the ceiling ([tenancy](../security/tenancy.md#quotas)).
3. Runs that never end hold the count. Look for runs stuck as running with `prism.agents.run.active` and a run's trace; cancel a run that
   should not continue.
4. Token and cost quotas are Prism Gateway's; their refusals are in its own telemetry.

## Budget stops rise

**Signal.** `prism.agents.budget.stops` rises: runs end on their step, token, cost or time limit (`run.step_limit`, `run.token_budget`,
`run.cost_budget`, `run.time_limit`), or on a detected loop (`run.loop_detected`).

1. Group by agent (`prism.agent.name`) and end reason. One agent is usually the cause, often after a change of its instructions, tools or
   model.
2. Trace one stopped run. A loop of the same tool call means the tool's result does not answer what the model asks; a run that needs more
   steps needs a higher limit on the agent, within the ceilings of `Prism:Agents:Limits:Ceiling`.
3. A cost stop with `limits.cost_unpriced` means a model has no price in Prism Gateway.

## Approvals wait too long

**Signal.** The 95th percentile of `prism.agents.approval.wait` grows, or approval requests (`prism.agents.approval.requests`) grow faster
than decisions; requests expire (`approval.expired`).

1. List the pending approvals of a tenant (`GET /approvals` of the server package, the operator console, or Prism AI Workflow's queue).
2. Check that approvers exist for the rule: an approval that names approvers who are not in your identity provider waits until it expires.
3. Check that notifications reach approvers: a lifecycle handler gets `ApprovalRequested` events
   ([extension points](../extending/README.md#lifecycle-handlers)).
4. If expiries are frequent, review the rule's expiry and its action on expiry
   ([approvals and questions](../guides/approvals-and-questions.md)).

## Sandbox executions fail

**Signal.** `prism.agents.sandbox.executions` with `prism.sandbox.outcome` other than success rises; `prism-agents-sandbox` is degraded; or
the executor's `prism.agents.sandbox.executor.queue_time` grows.

1. Run `prism-agents sandbox probe --host ./MyHost.dll` on an affected machine: it prints the level each provider establishes, or why it
   cannot. `sandbox.isolation_too_low` means the runtime (such as `runsc`) is missing or not registered with the engine.
2. Container provider: check the engine is up and its socket reachable by the host; check disk space for images and volumes; check that the
   images are pinned by digest and can be pulled (`sandbox.image_not_pinned`, `sandbox.unavailable`).
3. Remote provider: check the executor's `/healthz/ready`, its certificate, and the caller token; a refusal as busy means raising
   `MaxConcurrentSandboxes` or adding executors.
4. Many timeouts or limit outcomes for one agent are the code's own: raise that agent's sandbox limits within the deployment's, or fix its
   instructions.

See [sandbox setup](sandbox-setup.md).

## The database is slow

**Signal.** The 95th percentile of `prism.agents.store.duration` or `prism.agents.step.commit.duration` grows; `prism.agents.step.overhead`
grows with it.

1. Group `prism.agents.store.duration` by its operation to find the slow one.
2. Check the database's own monitoring: connections, locks, CPU and I/O, autovacuum. The step commit is one transaction per step; contention
   on one tenant's rows shows as slow commits for that tenant only.
3. Check `prism.agents.store.round_trips` for a rise in round trips per operation after an upgrade, and report it.
4. Command time-outs fail with `store.unavailable` after `Prism:Agents:Stores:PostgreSql:CommandTimeout`.

## A tenant deletion is overdue

**Signal.** `prism-agents-tenant-deletions` is degraded: a deletion has passed `Prism:Agents:Tenancy:DeletionDeadline`.

1. Check that some process runs the retention service (`Prism:Agents:Retention:Interval` set) with a management connection; tenant deletions
   are carried out only there ([retention and deletion](../security/retention-and-deletion.md#who-deletes-expired-content)).
2. Read that process's log for the deletion's failure, and `GET /admin/tenants/{tenant}/operations/{operationId}` for its progress.
3. A registered `IUserDataEraser` that fails holds the deletion; fix its service. The deletion resumes at the next pass.

## The audit chain does not verify

**Signal.** A scheduled `prism-agents audit verify` exits with 1 and names the first broken sequence.

1. Treat it as a security incident: a record was changed, removed or inserted outside Prism-Agents, or the database was restored to an
   inconsistent point.
2. Keep the evidence: export the chain around the broken sequence (`prism-agents audit export --from <n-100> --to <n+100>`) and keep earlier
   exports, which verify by themselves.
3. Check the database's own logs for writes by logins other than the runtime's, and who holds `prism_agents_owner` or a superuser.
4. Compare with the last backup ([backup and restore](backup-and-restore.md)). Do not "repair" the chain: the break is the record of what
   happened.

## A start-up refusal

**Signal.** An instance does not start, and its log names a setting with `configuration.invalid`.

The message names the key, what is wrong and what would be valid. `prism-agents config explain --config <files>` prints the effective
configuration and every error without starting the host ([the CLI](cli.md)). Common causes in production: an in-memory store, a development
key provider or authorizer, a connection string without verified TLS, a runtime login with too many privileges
([the database](database.md#roles-and-logins)).
