# Prism Workflow as Prism-RAG's workflow host

**Level:** Intermediate → Advanced · **Status:** Built on a branch — the port WP-3.15 is in release R1; the provider WP-6.18 (release R4) is built on Prism Workflow 1.1.1, from nuget.org, and passes `TCK-WORKFLOWHOST`

## In short

Every agent, ingestion and compilation run in Prism-RAG is an Agent Framework workflow, and something must keep each run alive: hold its lease, store its events, wait for a reply and recover it after a crash. Prism-RAG puts that "something" behind a port, the **workflow host** (`IWorkflowHost`, ADR-028). The built-in host needs only PostgreSQL. Prism Workflow is a second host: the same runs, executed by Prism Workflow's runtime inside Prism-RAG's own processes, with Prism Workflow's records in Prism-RAG's database under the same workspace isolation. What it adds is Prism Workflow's approval policies and its operations interface over Prism-RAG's runs; what it costs is a second set of tables and a framework version both products must share.

## Why a port

```mermaid
flowchart TB
    Modules["Agents · Ingestion · Compilation modules"] --> Service["WorkflowRunService<br/>what a run means: definition, quotas, the runs record, public events"]
    Service --> Port{{"IWorkflowHost<br/>what keeps a run alive"}}
    Port --> InProc["workflowhost.inprocess<br/>built-in, PostgreSQL only<br/>(R1)"]
    Port --> Prism Workflow["workflowhost.prismworkflow<br/>Prism Workflow's runtime, its stores on PostgreSQL<br/>(R4, WP-6.18)"]
    Port --> Memory["workflowhost.memory<br/>(tests)"]
```

`WorkflowRunService` stays the only entry point for modules, whichever host runs underneath. A host proves itself with the conformance kit `TCK-WORKFLOWHOST`: events in order with gap-free sequences, stored before they are delivered; late observers replay, then follow; a request suspends a run with nothing running, and a reply resumes it on any replica; a dead replica's run is taken over from its last checkpoint. The full division of work between the service and a host is in [design document 04, section 6.7](../../../design/04-ai-runtime-agent-framework.md).

## How the port maps onto Prism Workflow

A run is a Prism Workflow instance: the run id is its idempotency key, the workspace id its tenant. The plugin builds Prism Workflow's runtime in a container of its own, without its HTTP interface.

| The port asks | Prism Workflow answers with |
|---|---|
| `StartAsync` | Its instance launcher; an interactive start claims the instance at once on the replica that took it (`ClaimImmediately`), a detached one waits for a replica with the `runs` role |
| `ReplyAsync` | `RespondAsync` of its instance control: one answer wins, and the replica that took it resumes the run at once from the checkpoint that holds the request |
| `CancelAsync`, `ExpireAsync` | Instance control's cancel; an expiry is a compare-and-set from a suspension, so a reply that came first wins |
| `ObserveAsync` | Its event store read after a sequence, one host event per Prism Workflow event with the same sequence; woken at once on the replica that runs the instance, read at an interval on the others |
| `GetStateAsync` | Its instance store and its request store |
| `IWorkflowSource` (the graph of a run) | A run-time source of Prism Workflow's registry: `<kind>/<definition>` at the version of the definition's hash, resolved when first asked for |
| `IHostRunObserver` (a run came to rest) | A notification sink on the replica that made the transition |
| Checkpoints | The platform's checkpoint store, with every execution inside the platform's scope of the run's workspace |

| Prism Workflow needs | The plugin supplies |
|---|---|
| Instance, event, log, approval, gate-policy, audit and request stores | Seven stores on PostgreSQL in schema `prism_workflow` of the platform's database; every table derives `workspace_id` from the tenant under the row-level policy of ADR-022; created by the platform's migrator, and a host refuses to start against an older schema |
| A control channel between replicas | An adapter over the platform's event bus |
| Its dispatcher and approval sweeper | Started only on hosts with the `runs` role |

### What it adds, and what it costs

| Adds | Costs |
|---|---|
| **Approval policies per workspace** (`ApprovalPolicies`): gates set outside the canvas, with quorum, expiry, escalation and segregation of duties | **A second set of tables**, schema `prism_workflow`, migrated and backed up with the rest |
| **One operations surface** (`ExternalOperations`): with `InstanceInterface` on, Prism Workflow's instance interface over Prism-RAG's runs, under `/internal/prism-workflow`, read only and for platform administrators. A run is found by its run id: `GET /internal/prism-workflow/instances?correlationId=<run id>` with `X-Tenant-Id: <workspace id>` | **A shared framework version**: Prism-RAG and Prism Workflow must load one copy of Agent Framework, so neither can move its version alone |
| **Rerun** (`Rerun`) of a finished run | **A second runtime to understand** when diagnosing a run |

## The conditions, and where they stand

ADR-028 builds the provider only when four conditions hold. The probe WP-3.14 checks them with nine questions, each answered by a test. Its first run, on 2026-11-28 against Flowline 1.0.0, found three gaps: a request port could not be answered, a re-claimed instance replayed from its input, and agent updates were not stored. Flowline 1.1.0 closes them, and the re-run on 2026-12-12 passes every question ([report](../../spikes/flowline/REPORT.md), section 6).

| Condition (ADR-028, third point) | Re-run on Flowline 1.1.0 |
|---|---|
| Prism Workflow targets .NET 10 and the Agent Framework version Prism-RAG pins (1.28.0) | Holds: one copy of the framework is loaded |
| A workflow not registered at start-up can be run | Holds |
| Executors, events and request ports made by the canvas compiler behave as the conformance kit demands | Holds: a reply on another replica resumes from the checkpoint that holds the request, the node before a gate runs once, agent updates are stored; `TCK-WORKFLOWHOST` passes with no case skipped |
| The package restores from a feed with no credential | Holds: 1.1.1 restores from nuget.org |

## Choosing a host

| Choose | When |
|---|---|
| **Built-in** (`inprocess`, the default) | You want the fewest moving parts: PostgreSQL and nothing else. Every run behaves the same on either host; FR-EXT-009 requires it |
| **Prism Workflow** (`prismworkflow`) | You already operate Prism Workflow, or want its approval policies per workspace over Prism-RAG's runs |

Select it at start-up, on every host of the deployment:

```json
"PrismRag": {
  "Plugins": {
    "Load": { "Enabled": [ "workflowhost.prismworkflow" ] },
    "WorkflowHost": {
      "Provider": "prismworkflow",
      "Options": { "LeaseDuration": "00:01:00", "MaximumConcurrentRuns": 100 }
    }
  }
}
```

The plugin uses the platform's database and role unless `Options:ConnectionString` and `Options:ApplicationRole` say otherwise. Hosts with the `runs` role run Prism Workflow's dispatcher and approval sweeper; the others accept starts and run interactive ones themselves.

## Reference

| Item | Value |
|---|---|
| Port | `IWorkflowHost` in `PrismRag.Abstractions.Agents` |
| Conformance kit | `TCK-WORKFLOWHOST` |
| Plugin project | `src/Plugins/WorkflowHost/PrismRag.Plugins.WorkflowHost.PrismWorkflow` |
| Plugin id, provider key | `workflowhost.prismworkflow`, `prismworkflow` |
| Database schema | `prism_workflow`, in the platform's database |
| Package | `PrismAI.Workflow` 1.0.0 (Apache-2.0), referenced from source until it is on nuget.org |
| Operator interface | Prism Workflow's instance interface under `/internal/prism-workflow`, when `PrismRag:Plugins:WorkflowHost:Options:InstanceInterface` is `true` (off by default): platform administrators only, `GET` and `HEAD` only (a run is acted on through Prism-RAG's run API), left out of the API description, and under the workspace's row-level policy when `X-Tenant-Id` names one |
| Requirements | FR-EXT-009 (P0), FR-EXT-010 (P1) |
| Acceptance | `TCK-WORKFLOWHOST` passes on both hosts (`PrismWorkflowHostConformance`); no record of one workspace is readable from another (`PrismWorkflowStoreIsolationTests`); journey J3 with Prism Workflow selected (`JourneyJ3OnPrismWorkflowTests`) and the platform end to end on it (`EndToEndOnPrismWorkflowTests`: ingestion, and an agent run that suspends for input and resumes); a run found by its run id through Prism Workflow's instance interface (`EndToEndOnPrismWorkflowTests`, `PrismWorkflowInstanceInterfaceTests`) |

## Related

- [The Prism AI Suite](README.md) · [Suite architecture](suite-architecture.md) · [The offering](offering.md)
- [AI runtime](../architecture/ai-runtime.md) · [Agents and workflows](../guide/agents-and-workflows.md) · [Decisions](../architecture/decisions.md)
- [ADR-028](../../../design/09-architecture-decision-records.md#adr-028--the-workflow-host-is-a-port-prism-workflow-is-an-optional-provider) · [Design 03, §7.7](../../../design/03-plugin-architecture.md) · [Design 04, §6.7](../../../design/04-ai-runtime-agent-framework.md)
- Work packages: [WP-3.14 and WP-3.15](../../../implementation/04-phase-3-knowledge-and-ingestion.md), [WP-6.18](../../../implementation/07-phase-6-agents-and-workflows.md) · [Status tracker](../../../implementation/STATUS.md)
- Prism Workflow: [Embedding Prism Workflow](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md#embedding-prism-workflow) · [Human approval gates](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md#human-approval-gates)
