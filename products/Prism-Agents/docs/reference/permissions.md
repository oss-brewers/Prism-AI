# Permissions

Every operation that a caller outside your own code can reach asks the host's permission authorizer (`IPermissionAuthorizer`) for one
permission before it acts. Your authorizer decides from the caller's claims, roles or any other source; the default refuses everything, so a
host that exposes runs to callers must register one. A refusal is `auth.forbidden` (HTTP 403), it is recorded in the tenant's audit trail
as `authorization.refused`, and the error names neither the resource nor anything about it.

A permission is asked in a *scope*: `tenant` is the caller's tenant (or, for tenant administration and the audit trail, the tenant the
operator names); `system` is the reserved tenant `$system`, so that no grant inside a tenant reaches a read across tenants. Grant the
system-scope permissions to operators only.

## The permissions

Generated from `Prism.Agents.Security.Permissions` and checked by the documentation build.

<!-- BEGIN GENERATED: permissions -->
| Permission | Meaning |
|---|---|
| `runs.start` | Start a run through the server package. |
| `runs.read` | Read a run's record and its events. |
| `runs.read_content` | Read the content of a run: its output, messages, tool arguments and results, files, a reconstructed step. |
| `runs.read_all_tenants` | Read runs across tenants, through `IManagementReader`. |
| `runs.cancel` | Cancel a run. |
| `runs.suspend` | Suspend a run and resume it. |
| `runs.answer` | Answer a question a run asked. |
| `approvals.decide` | Decide an approval. |
| `sessions.continue_any` | Continue a session that belongs to another user of the tenant. |
| `settings.read` | Read a tenant's settings and quotas. |
| `settings.write` | Change a tenant's settings and quotas. |
| `policy.write` | Change approval overrides and guardrail policy. |
| `data.delete` | Delete a run, a session or a user's memory. |
| `tenants.manage` | Create, suspend, resume and delete a tenant. |
| `tenants.export` | Export a tenant. |
| `audit.read` | Read audit records. |
| `audit.export` | Export audit records. |
| `audit.verify` | Verify the audit chain. |
<!-- END GENERATED: permissions -->

Two rules that are not a single operation:

- Continuing a session that another user of the tenant started needs `sessions.continue_any`.
- A caller without `runs.read_content` still reads a run's metadata, with its content left out. That permission is asked, never demanded,
  by the read operations and by reading an approval request.

## The authorisation matrix

The permission each operation demands, with its scope and the resource the authorizer is given (`—` for an operation on the tenant as a
whole). The documentation build checks that this table is the one the authorisation tests run against the services. The routes of the
server package call these operations, so each route needs the same permission ([the HTTP interface](../operations/http-api.md)); a start
over HTTP also needs `runs.start` on the agent, and `runs.read` before a start that streams.

| Operation | Permission | Scope | Resource |
|---|---|---|---|
| `IRunReader.GetAsync` | `runs.read` | tenant | run |
| `IRunReader.ListAsync` | `runs.read` | tenant | — |
| `IRunReader.ListAcrossTenantsAsync` | `runs.read_all_tenants` | system | — |
| `IRunReader.GetResultAsync` | `runs.read` | tenant | run |
| `IRunReader.ReadStepsAsync` | `runs.read` | tenant | run |
| `IRunReader.ReadToolCallsAsync` | `runs.read` | tenant | run |
| `IRunReader.ReconstructStepAsync` | `runs.read_content` | tenant | run |
| `IRunReader.ReadEventsAsync` | `runs.read` | tenant | run |
| `IRunControl.GetApprovalRequestAsync` | `approvals.decide` | tenant | run |
| `IRunControl.ProposeArgumentsAsync` | `approvals.decide` | tenant | run |
| `IRunControl.DecideAsync` | `approvals.decide` | tenant | run |
| `IRunControl.AnswerAsync` | `runs.answer` | tenant | run |
| `IRunControl.CancelAsync` | `runs.cancel` | tenant | run |
| `IRunControl.SuspendAsync` | `runs.suspend` | tenant | run |
| `IRunControl.ResumeAsync` | `runs.suspend` | tenant | run |
| `IRunControl.OpenFileAsync` | `runs.read_content` | tenant | run |
| `ITenantAdministration.CreateAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.ReadSettingsAsync` | `settings.read` | tenant | — |
| `ITenantAdministration.UpdateSettingsAsync` | `settings.write` | tenant | — |
| `ITenantAdministration.UpdateApprovalPolicyAsync` | `policy.write` | tenant | — |
| `ITenantAdministration.ReadQuotasAsync` | `settings.read` | tenant | — |
| `ITenantAdministration.UpdateQuotasAsync` | `settings.write` | tenant | — |
| `ITenantAdministration.SuspendAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.ResumeAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.RequestDeletionAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.WithdrawDeletionAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.GetOperationAsync` | `tenants.manage` | tenant | — |
| `ITenantAdministration.ExportAsync` | `tenants.export` | tenant | — |
| `ITenantAdministration.DeleteRunAsync` | `data.delete` | tenant | run |
| `ITenantAdministration.DeleteSessionAsync` | `data.delete` | tenant | session |
| `ITenantAdministration.DeleteUserDataAsync` | `data.delete` | tenant | user |
| `ITenantAdministration.DeleteUserMemoryAsync` | `data.delete` | tenant | user |
| `ITenantAdministration.ListTenantsAsync` | `runs.read_all_tenants` | system | — |
| `IAuditReader.ReadAsync` | `audit.read` | tenant | — |
| `IAuditReader.ExportAsync` | `audit.export` | tenant | — |
| `IAuditReader.VerifyAsync` | `audit.verify` | tenant | — |
| `IAuditReader.ReadSystemAsync` | `audit.read` | system | — |
| `IAuditReader.ExportSystemAsync` | `audit.export` | system | — |
| `IAuditReader.VerifySystemAsync` | `audit.verify` | system | — |

The members of `IAuditReader` that take a tenant refuse the reserved tenant `$system`; its chain is read, exported and verified only through
the three members of the system scope, which a host should offer to operators alone.

## Writing an authorizer

Your authorizer receives the caller, the permission, the tenant and the resource. Keep it fast: it is given ten seconds, and one that throws
or does not answer in time refuses ([what fails closed](../security/fail-closed-inventory.md)). The sample `samples/Shared/ClaimsAuthorizer.cs`
grants permissions from claims, for development; [the security model](../security/README.md) explains where the authorizer sits.
