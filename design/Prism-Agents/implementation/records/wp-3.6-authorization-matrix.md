# WP-3.6 — The authorisation matrix

**Written by:** WP-3.6, 2026-12-24 · **Read by:** `AuthorizationMatrixTests` (`Prism-Agents/tests/Prism.Agents.Tests/Authorization`) · **Design:** [09, section 6](../../design/09-tenancy-security-and-audit.md)

Every operation that a caller outside the host's own code can reach is a member of one of the four services of design 09, section 6: `IRunReader`, `IRunControl`, `ITenantAdministration` and `IAuditReader`. Each takes the caller, and demands the permission below through the host's `IPermissionAuthorizer` before it acts. The test reads this table: a public member of those services with no row fails it, and so does a row with no member. For each row it calls the operation once with a caller granted that permission alone, which is not refused, and once with a caller granted every other permission, which is refused with `auth.forbidden` and an `authorization.refused` audit record, and whose error names neither the resource nor anything of it.

**Scope** says where the authorizer is asked: `tenant` in the caller's tenant (for `IRunReader` and `IRunControl`, the tenant the resolver gives the caller; for `ITenantAdministration` and `IAuditReader`, the tenant the caller names), and `system` in the reserved tenant `$system`, so that no grant within a tenant reaches a read across tenants (TEN-14). **Resource** is the `ResourceRef` the authorizer is given; `—` for an operation on the tenant.

`IAgentRunner`, `RunHandle` and `IRunHost` are not in the table: the first two are the host's own code, acting for a caller it has already judged, and the third is a port that these services call (design 09, section 6). One rule of the runner is a permission all the same: a start that continues a session another user of the tenant started needs `sessions.continue_any` (the session rule; `SessionAdmissionTests`, WP-5.1). `runs.start` is the server package's, which checks it for a caller over HTTP (WP-8.4).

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

A caller without `runs.read_content` reads a run's metadata with its content left out (`IRunReader`, `IRunControl.GetApprovalRequestAsync`); that permission is asked, never demanded, by those members. `policy.write` is demanded by `UpdateApprovalPolicyAsync`, and by `UpdateSettingsAsync` for a write that changes the approval policy (WP-4.9).
