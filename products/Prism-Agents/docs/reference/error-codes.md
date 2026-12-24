# Error codes and troubleshooting

Every failure Prism-Agents reports carries a stable code from one catalogue: in an `AgentException` (its `Error.Code`), in a run's result
when the run ends failed, in an event, and in the problem details of [the HTTP interface](../operations/http-api.md) (`code`). A code never
changes meaning and is never removed within a major version, so you can match on it. Each code has:

- a **kind**, which says what sort of failure it is and, over HTTP, gives the status: `Validation` 400, `Forbidden` and `PolicyDenied` 403,
  `NotFound` 404, `Conflict` and `Cancelled` 409, `Unprocessable` 422, `RateLimited` and `LimitExceeded` 429, `DependencyFailed` 503,
  `Unexpected` 500;
- whether **a retry can succeed**: `yes` means the same request may work later (respect `Retry-After` when it is given); `no` means
  something must change first.

The message of an error says what failed and how to fix it; it never holds a credential, and a refusal never names a resource the caller
may not see. When a run ends with an error, `prism-agents trace` shows the step where it happened ([the command-line tool](../operations/cli.md)).

The documentation build checks this page against the catalogue: every code has one row, with its kind and retry flag as the code defines them.

## Configuration and the host

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `unexpected` | Unexpected | no | A fault Prism-Agents did not expect. The cause is in the host's log, under the trace id of the error; report it with that log if it is not your own code's exception |
| `configuration.invalid` | Validation | no | A setting is missing or out of range, or the composition is inconsistent (for example a durable host with in-memory stores in production). The message names the key and what would be valid. Run `prism-agents config explain` to see the effective values ([configuration](../operations/configuration.md)) |
| `store.unavailable` | DependencyFailed | yes | The database did not answer, or a required write (such as an audit record) failed. Check the database and the connection string; the operation can be retried once it answers. `/health/ready` reports the stores |
| `host.start_refused` | Unprocessable | no | The run host refused the start, for example a process with the role `Worker`, or a host that is stopping. Start runs on a process with the role `All` or `Starter` ([run hosts](../guides/run-hosts.md)) |
| `host.lost` | DependencyFailed | yes | The run host lost track of the run, for example its process stopped without handing it over. A durable host resumes it on another instance; on the in-process host, start it again |
| `host.retries_exhausted` | DependencyFailed | no | A step failed on every attempt the host allows (`MaxAttempts`). The cause of the last attempt is in the run's events; fix it and start a new run |
| `host.erase_failed` | DependencyFailed | yes | The run host could not erase what it holds of a deleted run or tenant. Retention retries it; check the host's store if it persists |
| `host.not_supported` | Unprocessable | no | The run host does not offer the operation, for example the approval queue on the in-process host. Use the Prism AI Workflow host for it |
| `checkpoint.unsupported` | Unprocessable | no | A checkpoint was written in a format this release cannot read, which happens only after a rollback past a format change. Keep an instance of the newer build until those runs end ([upgrade](../operations/upgrade.md)) |
| `checkpoint.corrupt` | Unprocessable | no | A checkpoint failed its integrity check. The run cannot resume; restore from backup if it matters ([backup and restore](../operations/backup-and-restore.md)) |

## Tenants

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `tenant.unresolved` | Forbidden | no | The caller's tenant could not be resolved from its credential. Check the credential carries the claim your `ITenantResolver` reads; over HTTP an unauthenticated caller gets 401 ([tenancy](../security/tenancy.md)) |
| `tenant.suspended` | Forbidden | no | The tenant is suspended: new runs are refused. An operator resumes it with `prism-agents tenants resume` or the console |
| `tenant.unavailable` | DependencyFailed | yes | The tenant's settings could not be read, so nothing is allowed. Retry; check the tenant store if it persists |
| `tenant.not_found` | NotFound | no | No such tenant. Create it first (`prism-agents tenants create`, or `POST /admin/tenants/{tenant}`) |
| `tenant.deleting` | Conflict | no | The tenant's deletion has started, or its state does not allow the operation (for example withdrawing a deletion past its grace period) ([retention and deletion](../security/retention-and-deletion.md)) |
| `settings.exceeds_deployment` | Validation | no | A tenant's settings or quotas would widen what the deployment allows, such as a concurrent-run limit above `Prism:Agents:Quotas:MaxConcurrentRuns`. The message names the setting and the ceiling. Ask for less, or have the operator raise the deployment's value. The attempt is audited |
| `settings.version_conflict` | Conflict | no | The settings changed since you read them. Read them again, re-apply your change and write it over the new version |
| `quota.exceeded` | LimitExceeded | yes | The tenant is at a quota for now, such as its concurrent runs. Retry when a run ends; raise the tenant's quota within the ceiling if this is normal load |
| `quota.exhausted` | LimitExceeded | no | A quota of the tenant is used up for its period, such as a token or cost quota in Prism Gateway. It renews with the period, or an operator raises it |

## Agents and models

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `agent.unknown` | NotFound | no | No agent of that name is registered in this host. Check the name and that the host registers it ([defining agents](../guides/defining-agents.md)) |
| `agent.model_unknown` | Validation | no | The agent names a model that Prism Gateway does not know. Use a model of the gateway's catalogue, as `connection/model` ([models](../guides/models.md)) |
| `agent.version_conflict` | Conflict | no | Two definitions claim the same version of an agent with different content. Give the changed definition a new version |
| `agent.version_unavailable` | Unprocessable | no | The run started under an agent version no running build holds any more, and none reported it within `VersionGrace`. Keep a version in your build until `prism-agents runs versions` no longer lists it ([upgrade](../operations/upgrade.md)) |
| `agent.target_unknown` | Validation | no | The agent hands off or delegates to an agent that is not registered. Register the target ([multi-agent work](../guides/multi-agent.md)) |
| `model.capability_missing` | Unprocessable | no | The model lacks something the agent needs, such as tool calling, structured output, images or a hosted tool. Choose a model that has it |
| `model.auth_failed` | DependencyFailed | no | The provider refused the credential. Check the key in Prism Gateway's secrets for that connection |
| `model.rate_limited` | RateLimited | yes | The provider refused the call for load. The gateway retries within its policy; if the run fails with this, retry after `Retry-After` |
| `model.timeout` | DependencyFailed | yes | The model did not answer in time. Retry; for long answers raise the gateway's timeout for that model |
| `model.unavailable` | DependencyFailed | yes | The provider could not be reached. Retry, or configure a fallback model for the agent |
| `model.bad_request` | Unprocessable | no | The provider rejected the request, for example a parameter the model does not accept. The message gives the provider's reason; adjust the agent's model settings |
| `model.bad_response` | DependencyFailed | yes | The provider's answer could not be used. Usually transient; retry |
| `model.unknown` | NotFound | no | The tenant does not know this model. Check the gateway's catalogue and the tenant's model settings |
| `connection.unknown` | NotFound | no | The tenant does not know this connection. Check the connection is configured in Prism Gateway |
| `route.unknown` | NotFound | no | The tenant does not know this route of Prism Gateway. Check the route's name |
| `model.not_permitted` | PolicyDenied | no | The tenant may not use this model or connection. Change the agent's model, or permit it in the gateway's settings for the tenant |
| `endpoint.blocked` | PolicyDenied | no | A model endpoint the tenant supplied points at an address the outbound guard refuses (private, loopback or metadata addresses) |
| `gateway.unavailable` | DependencyFailed | yes | Prism Gateway could not evaluate a check, such as a quota. Retry; check the gateway's store |

## Tools, policy and approvals

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `tool.invalid` | Validation | no | A tool's definition is not valid, for example a duplicate name or a schema that does not parse. The message names the tool ([tools](../guides/tools.md)) |
| `tool.risk_missing` | Validation | no | A tool was added without a risk class. Give every tool one (`ReadOnly`, `StateChanging` or `Destructive`); the runtime does not guess |
| `tool.not_available` | Unprocessable | no | The tool is not available to this agent or tenant: not given to the agent, refused by the deployment's or tenant's tool policy, or a hosted tool the deployment does not permit (`Prism:Agents:Tools:HostedTools`) |
| `tool.arguments_invalid` | Validation | no | The model's arguments do not match the tool's schema. The model is told and usually corrects itself; if it persists, clarify the tool's description |
| `tool.failed` | DependencyFailed | no | The tool threw or its server failed. The model sees a short error; the details are in the host's log and the run's events |
| `tool.approval_unavailable` | Validation | no | A tool needs approval but no approval can be obtained, for example on a host or in a context that cannot wait for a person. Run it on a host that can park the run, or change the approval rule |
| `policy.not_permitted` | PolicyDenied | no | The tenant's policy does not permit the action |
| `policy.denied` | PolicyDenied | no | A policy refused the action, for example the tool policy refusing a call. The audit trail has the refusal |
| `policy.unavailable` | DependencyFailed | yes | A policy could not be evaluated, so the action was refused. Retry; see [what fails closed](../security/fail-closed-inventory.md) |
| `approval.rule_invalid` | Validation | no | An approval rule is not valid, for example a quorum larger than its approvers. The message names the rule ([approvals](../guides/approvals-and-questions.md)) |
| `approval.expired` | PolicyDenied | no | The approval request expired before anyone decided. The call was rejected or escalated, as the rule says |
| `approval.decision_refused` | Forbidden | no | The approver rules do not admit this decision: the person is not an approver, decided already, or is the requester where approval must come from someone else |
| `hook.vetoed` | PolicyDenied | no | A hook of your application vetoed the operation. The hook's reason is in the message ([guardrails and hooks](../guides/guardrails-and-hooks.md)) |
| `guardrail.blocked` | PolicyDenied | no | A guardrail blocked the content of the input, a tool call or the output |
| `guardrail.unavailable` | DependencyFailed | yes | A guardrail failed or did not answer in time, so the content was blocked. Retry; check the guardrail's service |
| `outbound.blocked` | PolicyDenied | no | The outbound guard refused the address of a request: a private, loopback, link-local or metadata address, a host not on an allow-list, or plain http where TLS is required. Allow the host for its purpose in `Prism:Agents:Http:Outbound` if it is meant to be reached |
| `auth.forbidden` | Forbidden | no | The caller lacks the permission the operation demands. Grant it in your authorizer ([permissions](permissions.md)) |

## Runs and their limits

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `run.idempotency_conflict` | Conflict | no | The idempotency key was already used for a different request. Use a new key for a new request |
| `run.not_found` | NotFound | no | The tenant has no such run, or the caller may not see it |
| `run.not_waiting` | Conflict | no | The run is not waiting for this answer or decision. Read its pending requests again |
| `run.already_answered` | Conflict | no | Someone already answered or decided this request |
| `run.not_suspended` | Conflict | no | Resume was asked of a run that is not suspended |
| `run.already_ended` | Conflict | no | The run has ended; it cannot be cancelled, suspended or answered |
| `run.not_ended` | Conflict | no | The run's result was asked for before it ended. Wait for its end, or read its events |
| `run.step_limit` | LimitExceeded | no | The run used its steps (`MaxSteps`, 25 by default). Raise the agent's limit within the ceiling, or make the task smaller |
| `run.token_budget` | LimitExceeded | no | The run used its token budget (`MaxTokens`) |
| `run.cost_budget` | LimitExceeded | no | The run used its cost budget (`MaxCost`) |
| `run.time_limit` | LimitExceeded | no | The run used its active time (`MaxActiveTime`). Time spent waiting for a person does not count |
| `run.loop_detected` | LimitExceeded | no | The model called the same tool with the same arguments too many times in a row (`RepeatedCallLimit`). Improve the tool's result or the instructions |
| `run.cancelled` | Cancelled | no | The run was cancelled by a caller, an operator or the host's shutdown of a non-durable run |
| `run.depth_limit` | LimitExceeded | no | A delegated or handed-off run would be deeper than the root run's `MaxDepth` |
| `run.agent_limit` | LimitExceeded | no | A run's tree would hold more agents than the root's `MaxAgents` |
| `output.invalid` | Unprocessable | no | The final output did not match the agent's schema after the allowed repairs (`MaxOutputRepairs`). Simplify the schema or the instructions |
| `limits.invalid` | Validation | no | A limit is zero, negative or not finite |
| `limits.above_ceiling` | Validation | no | A limit an agent or request asked for is above the deployment's ceiling (`Prism:Agents:Limits:Ceiling`) |
| `limits.cost_unpriced` | Validation | no | A cost budget is set for a model that has no price in Prism Gateway. Add the price, or set a token budget instead |

## Context, knowledge and sessions

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `context.window_exceeded` | LimitExceeded | no | What the step must send does not fit the model's window, even after the context strategy. Use a strategy that summarises, or a model with a larger window ([context and memory](../guides/context-and-memory.md)) |
| `context.strategy_rejected` | Unexpected | no | A context strategy produced a history that broke a tool call from its result; the window strategy was used instead. Reported, not fatal; fix or replace the strategy |
| `context.integrity_violated` | Unexpected | no | The history would separate a tool call from its result or lose the latest user message, so the step was not sent. A strategy of your own is the usual cause |
| `knowledge.unavailable` | DependencyFailed | yes | Prism-RAG could not be reached or refused the retrieval. Retry; check Prism-RAG and the identity the run retrieves as ([knowledge with Prism-RAG](../guides/knowledge-with-prism-rag.md)) |
| `session.busy` | Conflict | yes | Another run is advancing the same session. Wait for it to end and retry ([sessions](../guides/sessions.md)) |
| `session.expired` | Unprocessable | no | The session is past its retention and cannot be continued. Start a new session |
| `session.format_unsupported` | Unprocessable | no | A message of the session was written in a format this release cannot read, after a rollback past a format change |

## Sandbox and files

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `sandbox.unavailable` | DependencyFailed | yes | The sandbox's engine or executor could not be reached, or every sandbox is busy. Retry; check the engine and `/health/ready`'s optional checks ([sandbox setup](../operations/sandbox-setup.md)) |
| `sandbox.isolation_too_low` | Validation | no | The sandbox's isolation level is below `Prism:Agents:Sandbox:MinimumIsolation`, so no code runs. Use a stronger runtime (gVisor, Kata) or, knowingly, lower the minimum ([isolation levels](../security/sandbox-isolation-levels.md)) |
| `sandbox.image_not_pinned` | Validation | no | A sandbox image is named by tag. Name it by digest (`image@sha256:...`) |
| `sandbox.control_unavailable` | Unprocessable | no | The provider lacks a control the request needs, such as sessions or an allow-list of destinations |
| `file.corrupt` | Unprocessable | no | A stored file failed its checksum. Restore it from backup if it matters |
| `file.limit_exceeded` | LimitExceeded | no | A file is larger than a limit of `Prism:Agents:Files` or the sandbox allows ([files](../guides/files.md)) |
| `file.media_type_not_allowed` | PolicyDenied | no | The file's media type is not in `Prism:Agents:Files:AllowedMediaTypes` |
| `file.not_found` | NotFound | no | The run has no such file |

## Content protection

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `redaction.failed` | DependencyFailed | no | Your redactor failed, so the content was not stored and the operation failed. Fix the redactor; see the host's log ([secrets and content protection](../security/secrets-and-content-protection.md)) |
| `content.key_unavailable` | DependencyFailed | no | The key that encrypted the content is not available from the key provider. Restore the key; content cannot be read without it |
| `content.corrupt` | Unprocessable | no | Stored content failed its authentication: it was changed or damaged. Restore from backup and investigate |

## The HTTP interface

| Code | Kind | Retry | Meaning and what to do |
|---|---|---|---|
| `request.invalid` | Validation | no | The request is not well formed: a missing field, a wrong type, an unknown role. The message names the field |
| `request.too_large` | LimitExceeded | no | The body is larger than the server allows (one mebibyte by default) |
| `request.stream_limit` | RateLimited | yes | The caller holds as many open event streams as allowed (eight by default). Close one, then retry after `Retry-After` |
