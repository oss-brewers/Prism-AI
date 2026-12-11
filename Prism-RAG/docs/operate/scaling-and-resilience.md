# Scaling and resilience

**Level:** Beginner → Advanced · **Status:** Partly available — the job queue with leases, fair sharing and retries, the transactional outbox and inbox, graceful shutdown with a drain window and resilient outgoing HTTP exist on PostgreSQL; the role-specific workloads, autoscaling on queue metrics, alternative brokers and caches, and the per-dependency resilience pipelines arrive with later work packages (listed below)

## In short

The API host keeps no state of its own between requests, so you add API hosts for more request capacity. Background work goes through a job queue; you add workers (or raise their concurrency) when the queue grows. Nothing is lost when a process dies: work is written to the database in the same transaction as the change that caused it, jobs are leased rather than taken, and a lease that runs out puts the job back for another worker. When a host is asked to stop, it stops taking work, waits for what it is doing (30 seconds by default), and hands back the rest.

## Fundamentals

### What scales, on what signal

| Component | Scale on | Today |
|---|---|---|
| API host | CPU and open streams | Stateless: sessions and the hosts' Data Protection key ring are in the database |
| Workers per role | Queue depth and oldest-job age of the role's queue (`prismrag.jobs.queue.depth`, `prismrag.jobs.queue.age`) | The metrics exist; the role workloads do not yet |
| Scheduler | Fixed at two instances, guarded by leases | Designed |

The design's scale-out targets (API ×8, workers ×16) are tested by `HorizontalScaleScenario`, and host and dependency loss by the chaos suite ([Performance, load, soak and chaos](performance.md), WP-9.9). On Kubernetes, the assets of WP-9.7 scale the ingestion workers on the depth of their queue through KEDA, and the API on its processor ([Kubernetes](../deploy/kubernetes.md#autoscaling)).

### The path of a piece of background work

```mermaid
sequenceDiagram
    participant API as API host
    participant DB as PostgreSQL
    participant D as Outbox dispatcher
    participant Q as Job queue (queue.postgres)
    participant W as Worker
    API->>DB: save change + outbox row (one transaction)
    DB-->>D: NOTIFY prismrag_outbox
    D->>Q: enqueue job / publish event (same id)
    W->>Q: lease job (visibility timeout)
    loop every third of the timeout
        W->>Q: renew lease
    end
    W->>DB: effect + inbox record (one transaction)
    W->>Q: complete
```

1. **Outbox.** A change and the integration events and jobs it schedules are written in the same database transaction. If the transaction rolls back, nothing is sent. A save wakes the dispatcher at once through the PostgreSQL notification channel `prismrag_outbox`; without notifications it polls every five minutes. Every host runs a dispatcher; several dispatchers working one outbox send each message once.
2. **Order.** The events of one aggregate leave in the order they were raised. A message that keeps failing holds back only its own aggregate, and stops holding it back once set aside as dead.
3. **Leases.** A worker *leases* a job for a visibility timeout (`PrismRag:Jobs:Queues:<queue>:VisibilityTimeout`, 5 minutes by default) and renews the lease at a third of it. If the worker dies, the lease runs out and the job becomes leasable again. The plugin's reaper (every 30 seconds) returns expired leases and sets aside a job whose lease has run out `MaximumLeases` times (10).
4. **Inbox.** A consumer records the message id in the same transaction as its effect, so a message delivered twice has its effect once.
5. **Fair sharing.** Jobs are leased fairly across keys (for example workspaces): with 100 jobs of one workspace and 5 of another, the five are among the first ten leased.

Together these give the guarantee tested in WP-1.3 and WP-1.4: a worker or dispatcher that dies at any point loses nothing and applies nothing twice.

### Retries and dead letters

A job handler ends with one of four outcomes: *completed*, *cancelled* (removed, as when done), *retry* (with a reason and an optional delay) or *fail* (set aside for an operator). An exception thrown by the handler counts as a *retry* outcome. A job whose retries reach the limit is set aside with the reason `Gave up after <n> attempt(s): <reason>`. Retries back off exponentially: 5 seconds before the second attempt, doubling each time, at most 5 minutes, with ±20 % jitter, and the job is set aside after 5 attempts. Each of these is a setting under `PrismRag:Jobs:Retry`, and can be changed for one job type under `PrismRag:Jobs:Retry:JobTypes:<type>`. Jobs set aside are counted by `prismrag.jobs.queue.dead`.

Events on the bus have their own policy (plugin settings): first retry after 1 second, doubling to at most 5 minutes, set aside for a subscription after 20 failed deliveries.

### Graceful shutdown

On a stop signal (for example `SIGTERM` from a container runtime), each host:

1. stops taking new work — a worker no longer leases jobs;
2. waits for the work in flight for up to the drain window, `PrismRag:Host:ShutdownDrainSeconds` (30 seconds; 0 to 3600);
3. runs the release hooks whether or not the drain finished: leases and unfinished jobs are given back so that another host picks them up at once. A job given back by a stopping worker does not use up an attempt. A job that fails once its worker has begun to stop (for example because a client it uses is being disposed) is given back the same way: the failure is taken for the stop's, not counted as an attempt.
4. stops the workflow runs it executes (an ingestion run's pipeline, an agent's run) before its services are disposed: each rests at its last checkpoint, nothing that fails because of the stop is recorded against it, and its lease is released and the other hosts told, so that a host with the `runs` role carries it on at once instead of when the lease runs out. The step under way when the host stopped runs again there, as after a host that died.

The log shows `The replica … stopped and handed … run(s) over`.

The log shows `The host is stopping: no new work is taken; waiting up to … s for … piece(s) of work in flight`, and, if the window ends first, `The drain window ended with … piece(s) of work still in flight; they are given back for another host`.

Give the container runtime a stop timeout longer than the drain window, or it will kill the process before the release hooks run. The leases would still run out, but later.

**Designed:** API hosts letting in-flight requests finish before stopping (design document 07, section 9).

### Caches that every host keeps in step

Two caches are kept per host and evicted everywhere through PostgreSQL notifications: workspace memberships (cached for a minute, evicted by `prismrag_membership` so that a removed member is refused on the next request on every host) and runtime settings. If a host loses the notification connection it reconnects and starts its cache afresh.

### Resilience of outgoing calls

Every `HttpClient` a host creates through the client factory gets the standard resilience handler of `Microsoft.Extensions.Http.Resilience` (timeouts, retries with back-off, circuit breaker) and service discovery. Creating an `HttpClient` directly is a banned API, so no outgoing call escapes it. The job worker keeps trying when its queue fails, logging `The queue {Queue} failed; the worker tries again shortly` and waiting `PrismRag:Jobs:ErrorDelay` (5 seconds) between attempts; the outbox dispatcher logs `The outbox dispatcher cannot reach the database; it tries again after the poll interval`.

**Designed** (design document 07, section 9): per-dependency pipelines — the search store with 5-second query and 60-second bulk timeouts, two retries and a circuit breaker; the blob store with size-dependent timeouts; the database with the provider's execution strategy and a 30-second command timeout; model providers with their own pipeline (WP-2.8, R1).

## Tasks

### Serve a queue in a worker

```json
{
  "PrismRag": {
    "Jobs": {
      "Queues": {
        "ingestion": { "Concurrency": 4, "VisibilityTimeout": "00:10:00" }
      }
    }
  }
}
```

A host runs a job worker only for the queues listed, and only when a job-queue provider is selected. Raise `Concurrency` to run more jobs at once in one process; add processes to spread the load. Today no product job types exist yet: ingestion jobs arrive with WP-3.10 (R1).

### Run more than one API host

The API host holds no request state, the membership and settings caches are evicted across hosts, and rate limits are counted per host. The hosts' Data Protection key ring is in the database, so any API host reads the session cookies, anti-forgery and embed tokens another issued, and the load balancer needs no sticky sessions; every host must be given the same key-encryption key ([Security hardening](security-hardening.md#3-the-hosts-own-data-protection-key-ring)).

### Watch the queue

Look at `prismrag.jobs.queue.depth` and `prismrag.jobs.queue.age` per queue in the dashboard ([Monitoring and health](monitoring-and-health.md)). A growing age means the workers serving that queue cannot keep up: add workers or concurrency. A non-zero `prismrag.jobs.queue.dead` means jobs were set aside; inspect, re-drive or discard them on the admin console's **Dead-lettered jobs** page or through `/api/v1/admin/jobs/dead-letters` ([Administration](../guide/administration.md#dead-lettered-jobs)); or with `prismrag admin jobs list|redrive|discard` (WP-9.4, awaiting review). Raise a queue's concurrency at run time with the setting `jobs.concurrency`.

## Reference

| Key | Default | Effect |
|---|---|---|
| `PrismRag:Jobs:Queues:<queue>:Concurrency` | `1` | Jobs of the queue run at once in this host |
| `PrismRag:Jobs:Queues:<queue>:VisibilityTimeout` | `00:05:00` | Lease length; renewed at a third |
| `PrismRag:Jobs:Retry:BaseDelay` / `MaximumDelay` / `MaximumAttempts` / `Jitter` | `00:00:05` / `00:05:00` / `5` / `0.2` | Retry policy |
| `PrismRag:Jobs:ErrorDelay` | `00:00:05` | Wait after the queue failed |
| `PrismRag:Jobs:StatisticsInterval` | `00:00:15` | Refresh of the queue metrics |
| `PrismRag:Host:ShutdownDrainSeconds` | `30` | Drain window |
| `queue.postgres` `PollInterval` | `00:00:05` | Wait for a notification before looking anyway |
| `queue.postgres` `MaximumLeases` | `10` | Leases a job may have before the reaper sets it aside |
| `queue.postgres` `ReaperInterval` | `00:00:30` | Reaper period |
| `queue.postgres` `EventVisibilityTimeout` | `00:05:00` | How long a subscription's handler holds an event |
| `queue.postgres` `EventRetryDelay` / `EventMaximumRetryDelay` / `EventMaximumDeliveries` | `00:00:01` / `00:05:00` / `20` | Event redelivery |
| `queue.postgres` `EventRetention` | `01:00:00` | How long a delivered event is kept for diagnosis |

The `queue.postgres` settings go under `PrismRag:Plugins:JobQueue:Options` (or the `EventBus` or `Leases` port's `Options`, or `PrismRag:Plugins:Catalogue:queue.postgres`).

| Designed, not yet built | Arrives with |
|---|---|
| `PrismRag:Host:Concurrency:<role>` (design document 01, section 8) — the code uses `PrismRag:Jobs:Queues:<queue>:Concurrency` instead | Not scheduled as a rename; see [Configuration](configuration.md) |
| NATS, RabbitMQ, Azure Service Bus queues; Redis/Valkey cache and leases | WP-9.6 (R3) |

## Related

- [Deployment profiles](deployment-profiles.md) · [Monitoring and health](monitoring-and-health.md) · [Configuration](configuration.md)
- [Architecture: system overview](../architecture/system-overview.md)
- Design document 07, [sections 9 and 10.3](../../../design/07-api-security-operations.md); design document 01, [section 8](../../../design/01-architecture-overview.md)
- [Phase 1, WP-1.3 and WP-1.4](../../../implementation/02-phase-1-platform-core.md)
