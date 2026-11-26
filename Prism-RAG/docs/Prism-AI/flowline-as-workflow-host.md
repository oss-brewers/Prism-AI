# Prism Flowline as Prism-RAG's workflow host

**Level:** Intermediate → Advanced · **Status:** Designed — the probe WP-3.14, the port WP-3.15 (release R1) and the provider WP-6.18 (release R3); nothing on this page can be configured yet

## In short

Every agent, ingestion and compilation run in Prism-RAG is an Agent Framework workflow, and something must keep each run alive: hold its lease, store its events, wait for a reply and recover it after a crash. Prism-RAG puts that "something" behind a port, the **workflow host** (`IWorkflowHost`, ADR-028). The built-in host needs only PostgreSQL. Prism Flowline is designed as a second host: the same runs, executed by Flowline's runtime inside Prism-RAG's own processes, with Flowline's records in Prism-RAG's database under the same workspace isolation. What it adds is Flowline's approval policies and its operations interface over Prism-RAG's runs; what it costs is a second set of tables and a framework version both products must share.

## Why a port

```mermaid
flowchart TB
    Modules["Agents · Ingestion · Compilation modules"] --> Service["WorkflowRunService<br/>what a run means: definition, quotas, the runs record, public events"]
    Service --> Port{{"IWorkflowHost<br/>what keeps a run alive"}}
    Port --> InProc["workflowhost.inprocess<br/>built-in, PostgreSQL only<br/>(R1)"]
    Port --> Flowline["workflowhost.flowline<br/>Flowline's runtime, its stores on PostgreSQL<br/>(R3, WP-6.18)"]
    Port --> Memory["workflowhost.memory<br/>(tests)"]
```

`WorkflowRunService` stays the only entry point for modules, whichever host runs underneath. A host proves itself with the conformance kit `TCK-WORKFLOWHOST`: events in order with gap-free sequences, stored before they are delivered; late observers replay, then follow; a request suspends a run with nothing running, and a reply resumes it on any replica; a dead replica's run is taken over from its last checkpoint. The full division of work between the service and a host is in [design document 04, section 6.7](../../../design/04-ai-runtime-agent-framework.md).

## How the port maps onto Flowline

| The port asks | Flowline answers with |
|---|---|
| `StartAsync` | Its instance launcher; the run id is the instance's idempotency key and the workspace id its tenant |
| `ReplyAsync`, `CancelAsync` | Instance control |
| `ObserveAsync` | Its event store read after a sequence, then its notification bus |
| `GetStateAsync` | Its instance and approval stores |
| `IWorkflowSource` (the graph of a run) | A registry that resolves a definition when it is first asked for: Flowline's run-time source, `IWorkflowDefinitionSource` |
| `IHostRunObserver` (a run came to rest) | A sink that fires when an instance suspends, completes, fails, is cancelled or expires |
| Checkpoints | The platform's checkpoint store, registered before Flowline looks for one |

| Flowline needs | The plugin supplies |
|---|---|
| Instance, event, log, approval, gate-policy and audit stores | Six stores on PostgreSQL in schema `flowline` of the platform's database; every table carries `workspace_id` under the row-level policy of ADR-022; created by the platform's migrator |
| A blob store for large payloads | An adapter over the platform's blob port |
| A notification bus and a control channel between replicas | Adapters over the platform's event bus |
| Its dispatcher and sweepers | Started only on hosts with the `runs` role |

### What it adds, and what it costs

| Adds | Costs |
|---|---|
| **Approval policies per workspace** (`ApprovalPolicies`): gates set outside the canvas, with quorum, expiry, escalation and segregation of duties | **A second set of tables**, schema `flowline`, migrated and backed up with the rest |
| **One operations surface** (`ExternalOperations`): Flowline's instance interface and control plane show and act on Prism-RAG's runs, found by their run id, when an operator maps the interface under `/internal/flowline` | **A shared framework version**: Prism-RAG and Flowline must load one copy of Agent Framework, so neither can move its version alone |
| **Rerun** (`Rerun`) of a finished run | **A second runtime to understand** when diagnosing a run |

## The conditions, and where they stand

ADR-028 builds the provider only when four conditions hold. The probe WP-3.14 checks them with nine questions, each answered by a test. The probe has **not run yet**. The table below records what Flowline's own repository says about each condition at the time of writing; the probe's report, not this page, decides.

| Condition (ADR-028, third point) | What Flowline's repository states | Checked by the probe? |
|---|---|---|
| Flowline targets .NET 10 and the Agent Framework version Prism-RAG pins (1.28.0) | Yes: `net10.0` and Agent Framework `1.28.0` on `master` | Not yet — question 1 (one copy of the framework) |
| A workflow not registered at start-up can be run | Yes: run-time sources (`IWorkflowDefinitionSource`, `AddWorkflowSource`), with tenant-private definitions; runs resume and retry on any replica | Not yet — question 2 |
| Executors, events and request ports made by the canvas compiler behave as the conformance kit demands | Partly stated: `Node(Executor)` gives any Agent Framework executor a gate and an unchanged event stream, `Gate<T>` gates agents, ports and sub-workflows, and every engine event is recorded (`agent.update`, `agent.response`). Flowline's wiki also names a gap: an instance parked on an approval re-runs its graph from the start after the decision | Not yet — questions 3, 4 and 5 |
| The package restores from a feed with no credential | Yes: `OssBrewers.Prism.Flowline` 1.0.0 on nuget.org, with its contract kit `OssBrewers.Prism.Flowline.Testing` | Not yet — question 9, with the licence gate |

Questions 6 to 8 of the probe (first-event latency of an interactive start, idempotent child runs, the runtime without its HTTP interface and with background services limited to one role) have no counterpart among the conditions but shape the mapping.

```mermaid
flowchart LR
    P["WP-3.14 probe<br/>nine questions → REPORT.md"] -->|conditions hold| W["WP-6.18 provider<br/>workflowhost.flowline (R3)"]
    P -->|a condition fails| A["New decision record:<br/>provider withdrawn, port kept"]
    Port["WP-3.15 port, in-memory host, TCK-WORKFLOWHOST"] --> W
    W -->|not ready when Phase 6 is| R4["Moves to R4,<br/>logged as a deviation"]
```

## Choosing a host (as designed)

| Choose | When |
|---|---|
| **Built-in** (`inprocess`, the default) | You want the fewest moving parts: PostgreSQL and nothing else. Every run behaves the same on either host; FR-EXT-009 requires it |
| **Flowline** (`flowline`) | You already operate Flowline, or want its approval policies per workspace and its instance interface over Prism-RAG's runs |

The designed setting is `PrismRag:Plugins:WorkflowHost:Provider` (`inprocess` or `flowline`), read at start-up. It does not exist yet: it arrives with WP-3.15 and, for `flowline`, WP-6.18.

## Reference

| Item | Value (designed) |
|---|---|
| Port | `IWorkflowHost` in `PrismRag.Abstractions.Agents` |
| Conformance kit | `TCK-WORKFLOWHOST` |
| Plugin project | `src/Plugins/WorkflowHost/PrismRag.Plugins.WorkflowHost.Flowline` |
| Plugin id, provider key | `workflowhost.flowline`, `flowline` |
| Database schema | `flowline`, in the platform's database |
| Operator interface | Flowline's instance interface, optionally mapped under `/internal/flowline` |
| Requirements | FR-EXT-009 (P0), FR-EXT-010 (P1) |
| Acceptance | `TCK-WORKFLOWHOST` passes on both hosts; journey J3 passes with Flowline selected (`JourneyJ3OnFlowlineTests`); a run is found through Flowline's instance interface; no record of one workspace is readable from another (`FlowlineStoreIsolationTests`) |

## Related

- [The Prism AI Suite](README.md) · [Suite architecture](suite-architecture.md) · [The offering](offering.md)
- [AI runtime](../architecture/ai-runtime.md) · [Agents and workflows](../guide/agents-and-workflows.md) · [Decisions](../architecture/decisions.md)
- [ADR-028](../../../design/09-architecture-decision-records.md#adr-028--the-workflow-host-is-a-port-prism-flowline-is-an-optional-provider) · [Design 03, §7.7](../../../design/03-plugin-architecture.md) · [Design 04, §6.7](../../../design/04-ai-runtime-agent-framework.md)
- Work packages: [WP-3.14 and WP-3.15](../../../implementation/04-phase-3-knowledge-and-ingestion.md), [WP-6.18](../../../implementation/07-phase-6-agents-and-workflows.md) · [Status tracker](../../../implementation/STATUS.md)
- Flowline: [Embedding Flowline](https://github.com/oss-brewers/Prism-Flowline/blob/master/docs/wiki.md#embedding-flowline) · [Human approval gates](https://github.com/oss-brewers/Prism-Flowline/blob/master/docs/wiki.md#human-approval-gates)
