# WP-3.6 — The authorisation matrix

**Written by:** WP-3.6, 2026-12-24 · **Read by:** `AuthorizationMatrixTests` (`products/Prism-Agents/tests/Prism.Agents.Tests/Authorization`) · **Design:** [09, section 6](../../design/09-tenancy-security-and-audit.md)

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

*Added 2026-12-24 (WP-9.4, R-22):* the members of `IAuditReader` that take a tenant refuse the reserved tenant `$system` before any permission is asked; its chain is read, exported and verified through the three members of the system scope, which a host maps to an operator's interface alone.

A caller without `runs.read_content` reads a run's metadata with its content left out (`IRunReader`, `IRunControl.GetApprovalRequestAsync`); that permission is asked, never demanded, by those members. `policy.write` is demanded by `UpdateApprovalPolicyAsync`, and by `UpdateSettingsAsync` for a write that changes the approval policy (WP-4.9).

## The routes of the server package

*Added 2026-12-24 by WP-8.4 ([design 11, section 9](../../design/11-observability-hosting-and-operations.md)).* Every route of `Prism.Agents.Server` calls one operation of the table above, which demands its permission through the gate, or demands it itself through `IPermissionGate`, the same gate: `runs.start` on the agent for a start (and `runs.read` before a start that streams), and `approvals.decide` before the queue is asked. The server's `AuthorizationMatrixTests` (`products/Prism-Agents/tests/Prism.Agents.Server.Tests`) reads this table: a route the package maps with no row fails it, and so does a row with no route; each route is called with a caller granted its permission alone, which is not refused, and with a caller granted every other permission, which is refused with 403, `auth.forbidden` and an `authorization.refused` record. Scope and resource are as above; the tenant of a route under `/admin/tenants/{tenant}` is the one it names. *Added 2026-12-24 by WP-8.11 ([design 11, section 9.1](../../design/11-observability-hosting-and-operations.md)):* `GET /runs/{runId}/pending` and `GET /runs/{runId}/files`, the routes the operator console needs; each finds the run in the caller's tenant alone and then demands its permission through `IPermissionGate` (`OperatorConsoleRoutesTests`).

| Route | Permission | Scope | Resource |
|---|---|---|---|
| `POST /agents/{agent}/runs` | `runs.start` | tenant | agent |
| `GET /runs` | `runs.read` | tenant | — |
| `GET /runs/{runId}` | `runs.read` | tenant | run |
| `GET /runs/{runId}/result` | `runs.read` | tenant | run |
| `GET /runs/{runId}/events` | `runs.read` | tenant | run |
| `GET /runs/{runId}/files/{fileId}` | `runs.read_content` | tenant | run |
| `GET /runs/{runId}/pending` | `runs.read` | tenant | run |
| `GET /runs/{runId}/files` | `runs.read_content` | tenant | run |
| `GET /runs/{runId}/approvals/{requestId}` | `approvals.decide` | tenant | run |
| `PUT /runs/{runId}/approvals/{requestId}` | `approvals.decide` | tenant | run |
| `POST /runs/{runId}/approvals/{requestId}` | `approvals.decide` | tenant | run |
| `GET /approvals` | `approvals.decide` | tenant | — |
| `POST /runs/{runId}/inputs/{requestId}` | `runs.answer` | tenant | run |
| `POST /runs/{runId}/cancel` | `runs.cancel` | tenant | run |
| `POST /runs/{runId}/suspend` | `runs.suspend` | tenant | run |
| `POST /runs/{runId}/resume` | `runs.suspend` | tenant | run |
| `GET /tenant/settings` | `settings.read` | tenant | — |
| `PUT /tenant/settings` | `settings.write` | tenant | — |
| `PUT /tenant/approval-policy` | `policy.write` | tenant | — |
| `GET /tenant/quotas` | `settings.read` | tenant | — |
| `PUT /tenant/quotas` | `settings.write` | tenant | — |
| `DELETE /runs/{runId}` | `data.delete` | tenant | run |
| `DELETE /sessions/{sessionId}` | `data.delete` | tenant | session |
| `DELETE /users/{userId}/data` | `data.delete` | tenant | user |
| `DELETE /users/{userId}/memory` | `data.delete` | tenant | user |
| `GET /admin/tenants` | `runs.read_all_tenants` | system | — |
| `GET /admin/runs` | `runs.read_all_tenants` | system | — |
| `POST /admin/tenants/{tenant}` | `tenants.manage` | tenant | — |
| `POST /admin/tenants/{tenant}/suspend` | `tenants.manage` | tenant | — |
| `POST /admin/tenants/{tenant}/resume` | `tenants.manage` | tenant | — |
| `POST /admin/tenants/{tenant}/deletion` | `tenants.manage` | tenant | — |
| `DELETE /admin/tenants/{tenant}/deletion` | `tenants.manage` | tenant | — |
| `GET /admin/tenants/{tenant}/operations/{operationId}` | `tenants.manage` | tenant | — |
| `GET /admin/tenants/{tenant}/export` | `tenants.export` | tenant | — |

Prism AI Workflow's routes, mapped by `MapPrismAgentsWorkflowApi`, are held to the permission of the library's matching operation by the filter in front of them (`WorkflowApiFilterTests`): `GET /approvals` and `POST /approvals/{approvalId}/decision` need `approvals.decide`; `GET /instances/{id}` and `GET /instances/{id}/logs` need `runs.read`; `POST /instances/{id}/cancel` needs `runs.cancel`; `POST /instances/{id}/suspend` and `/resume` need `runs.suspend`; `GET /workflows/{name}/versions/{version}/nodes` needs `settings.read`; `PUT` and `DELETE /workflows/{name}/versions/{version}/nodes/{executorId}` need `policy.write`, for a `tool:` or `risk:` subject only. An instance of an agent's run is authorised as that run; every other route of that interface is not found.
