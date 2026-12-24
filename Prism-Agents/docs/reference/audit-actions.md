# Audit actions

Every record of the audit trail names its action, its outcome and the kind of actor that performed it. These tables list each value a
record can carry; they are generated from the code and checked by the documentation build. How the trail is kept, verified, exported and
purged is in [the audit trail](../security/audit-trail.md).

## Actions

<!-- BEGIN GENERATED: actions -->
| Action | Meaning |
|---|---|
| `tool.call` | A tool call ran, with its result: written by the step journal with the result (T4). Target: the tool. |
| `tool.denied` | Screening denied a call. Target: the tool, with the code of the refusal. |
| `approval.requested` | An approval was requested. Target: the approval. |
| `approval.decision` | An approval was decided. Target: the approval. |
| `approval.decision_refused` | A decision on an approval was refused. Target: the approval. |
| `approval.escalated` | An approval's time passed and it was offered to its escalation approvers as well. Target: the approval. |
| `guardrail.verdict` | A guardrail gave its verdict. Target: the guardrail, with the stage and the verdict. |
| `sandbox.execution` | Code ran in a sandbox. Target: the sandbox. |
| `knowledge.retrieve` | Knowledge was retrieved through Prism-RAG. Target: the datasets. |
| `outbound.blocked` | The outbound guard refused a destination. Target: the destination's host. |
| `settings.change` | A tenant's settings changed. Target: the tenant, with the names of the changed fields. |
| `policy.change` | A tenant's approval overrides or guardrail policy changed. Target: the tenant. |
| `policy.unavailable` | A tenant's approval policy could not be read, so the call was made to wait for approval. Target: the tool. |
| `quota.change` | A tenant's quotas changed. Target: the tenant. |
| `tenant.create` | A tenant was created. Target: the tenant. |
| `tenant.suspend` | A tenant was suspended. Target: the tenant. |
| `tenant.resume` | A tenant was resumed. Target: the tenant. |
| `tenant.delete` | A tenant was deleted. Target: the tenant. |
| `tenant.export` | A tenant was exported. Target: the tenant. |
| `data.delete` | A run, a session or a user's data was deleted. Target: the run, the session or the user. |
| `run.cancel` | A run was cancelled. Target: the run. |
| `run.suspend` | A run was suspended. Target: the run. |
| `run.resume` | A run was resumed. Target: the run. |
| `audit.export` | A range of the audit trail was exported. Target: the range. |
| `audit.verify` | A range of the audit trail was verified. Target: the range. |
| `runs.read_all_tenants` | Runs were read across tenants. Target: the query. |
| `run.reconstruct` | A step of a run was reconstructed, its content read. Target: the run. |
| `authorization.refused` | An operation was refused for want of a permission. Target: the operation's resource. |
| `tenant.unresolved` | A call whose tenant could not be resolved was refused, in the chain of `$system`. |
<!-- END GENERATED: actions -->

## Outcomes

<!-- BEGIN GENERATED: outcomes -->
| Outcome | Meaning |
|---|---|
| `succeeded` | The action was done. |
| `failed` | The action was attempted and failed. |
| `denied` | The action was refused. |
<!-- END GENERATED: outcomes -->

A denied action is recorded as well as an allowed one: a refused permission (`authorization.refused`), a tool call the policy refused
(`tool.denied`), a quota change above the deployment's ceiling (`quota.change` with the outcome `denied`).

## Kinds of actor

<!-- BEGIN GENERATED: actors -->
| Kind of actor | Meaning |
|---|---|
| `user` | A person, through the host: a caller or an end user. |
| `agent` | An agent of a run. |
| `service` | A program acting with its own credentials, such as the command-line tool. |
| `system` | Prism-Agents itself. |
<!-- END GENERATED: actors -->
