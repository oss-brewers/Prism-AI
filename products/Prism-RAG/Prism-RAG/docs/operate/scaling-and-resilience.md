# Scaling and resilience

**Level:** Beginner → Advanced · **Status:** Available — the job queue with leases, fair sharing and retries, the transactional outbox and inbox, graceful shutdown with a drain window, the role-specific workloads and autoscaling of the Scale profile, the brokers and caches of the scale-out profiles, and resilient outgoing HTTP

## In short

The API host keeps no state of its own between requests, so you add API hosts for more request capacity. Background work goes through a job queue; you add workers (or raise their concurrency) when the queue grows. Nothing is lost when a process dies: work is written to the database in the same transaction as the change that caused it, jobs are leased rather than taken, and a lease that runs out puts the job back for another worker. When a host is asked to stop, it stops taking work, waits for what it is doing (30 seconds by default), and hands back the rest.

## Fundamentals

### What scales, on what signal

| Component | Scale on | Today |
|---|---|---|
| API host | CPU and open streams | Stateless: nothing of an answer is stored, and the hosts' key ring is in the database |
| Workers per role | Queue depth and oldest-job age of the role's queue (`prism.rag.jobs.queue.depth`, `prism.rag.jobs.queue.age`) | The ingestion workers scale on their queue on Kubernetes |
| Scheduler | Any number of instances: each piece of housekeeping is guarded by a lease, so one instance does it at a time | Available |

The design's scale-out targets (API ×8, workers ×16) are tested by `HorizontalScaleScenario`, and host and dependency loss by the chaos suite ([Performance, load, soak and chaos](performance.md)). On Kubernetes, the Scale profile scales the ingestion workers on the depth of their queue through KEDA, and the API on its processor ([Kubernetes](../deploy/kubernetes.md#autoscaling)).

### The path of a piece of background work

![The path of a piece of background work](images/path-piece-background-work.svg)

1. **Outbox.** A change and the integration events and jobs it schedules are written in the same database transaction. If the transaction rolls back, nothing is sent. A save wakes the dispatcher at once through the PostgreSQL notification channel `prismrag_outbox`; without notifications it polls every five minutes. Every host runs a dispatcher; several dispatchers working one outbox send each message once.
2. **Order.** The events of one aggregate leave in the order they were raised. A message that keeps failing holds back only its own aggregate, and stops holding it back once set aside as dead.
3. **Leases.** A worker *leases* a job for a visibility timeout (`Prism:Rag:Jobs:Queues:<queue>:VisibilityTimeout`, 5 minutes by default) and renews the lease at a third of it. If the worker dies, the lease runs out and the job becomes leasable again. The plugin's reaper (every 30 seconds) returns expired leases and sets aside a job whose lease has run out `MaximumLeases` times (10).
4. **Inbox.** A consumer records the message id in the same transaction as its effect, so a message delivered twice has its effect once.
5. **Fair sharing.** Jobs are leased fairly across keys (the tenant): with 100 jobs of one tenant and 5 of another, the five are among the first ten leased.

Together these give the guarantee the queue and outbox tests hold: a worker or dispatcher that dies at any point loses nothing and applies nothing twice.

### Retries and dead letters

A job handler ends with one of four outcomes: *completed*, *cancelled* (removed, as when done), *retry* (with a reason and an optional delay) or *fail* (set aside for an operator). An exception thrown by the handler counts as a *retry* outcome. A job whose retries reach the limit is set aside with the reason `Gave up after <n> attempt(s): <reason>`. Retries back off exponentially: 5 seconds before the second attempt, doubling each time, at most 5 minutes, with ±20 % jitter, and the job is set aside after 5 attempts. Each of these is a setting under `Prism:Rag:Jobs:Retry`, and can be changed for one job type under `Prism:Rag:Jobs:Retry:JobTypes:<type>`. Jobs set aside are counted by `prism.rag.jobs.queue.dead`.

Events on the bus have their own policy (plugin settings): first retry after 1 second, doubling to at most 5 minutes, set aside for a subscription after 20 failed deliveries.

### Graceful shutdown

On a stop signal (for example `SIGTERM` from a container runtime), each host:

1. stops taking new work — a worker no longer leases jobs;
2. waits for the work in flight for up to the drain window, `Prism:Rag:Host:ShutdownDrainSeconds` (30 seconds; 0 to 3600);
3. runs the release hooks whether or not the drain finished: leases and unfinished jobs are given back so that another host picks them up at once. A job given back by a stopping worker does not use up an attempt. A job that fails once its worker has begun to stop (for example because a client it uses is being disposed) is given back the same way: the failure is taken for the stop's, not counted as an attempt.
The log shows `The host is stopping: no new work is taken; waiting up to … s for … piece(s) of work in flight`, and, if the window ends first, `The drain window ended with … piece(s) of work still in flight; they are given back for another host`.

Give the container runtime a stop timeout longer than the drain window, or it will kill the process before the release hooks run. The leases would still run out, but later.

### Caches that every host keeps in step

Runtime settings are cached in every host and evicted everywhere through PostgreSQL notifications; a host that loses
the notification connection reconnects and starts its cache afresh. A validated API key is cached for
`Prism:Rag:Access:KeyCacheLifetime` (60 seconds) and a principal's grants for 30 seconds, so a revocation reaches every
host within that time.

### Resilience of outgoing calls

Every `HttpClient` a host creates through the client factory gets the standard resilience handler of `Microsoft.Extensions.Http.Resilience` (timeouts, retries with back-off, circuit breaker) and service discovery. Creating an `HttpClient` directly is a banned API, so no outgoing call escapes it. The job worker keeps trying when its queue fails, logging `The queue {Queue} failed; the worker tries again shortly` and waiting `Prism:Rag:Jobs:ErrorDelay` (5 seconds) between attempts; the outbox dispatcher logs `The outbox dispatcher cannot reach the database; it tries again after the poll interval`.

Model calls are Prism Gateway's: it retries a call that may pass and breaks the circuit of a connection that keeps failing, and passes its refusals on with their codes and whether they may pass. Prism-RAG does not retry a model call itself. Every model-driven step has a bound on rounds, tokens and time, and reaching it returns what there is with its completeness rather than an error.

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

A host runs a job worker only for the queues listed, and only when a job-queue provider is selected. The queues are `ingestion` (ingestion runs, thumbnails, search maintenance, dataset purges, tenant erasure and export), `memory` (extraction after a write), `connectors` (sync and prune) and `webhooks`. Raise `Concurrency` to run more jobs at once in one process; add processes to spread the load.

### Run more than one API host

The API host holds no request state: an answer is computed and streamed in the request and nothing of it is kept, the settings caches are evicted across hosts, and rate limits are counted per host. The hosts' key ring is in the database, so any API host resolves a passage handle another issued, and the load balancer needs no sticky sessions; every host must be given the same key-encryption key ([Security hardening](security-hardening.md#3-secrets-and-the-key-rings)). An answer's stream is not resumable: a client whose connection drops asks again. An ingestion progress stream is, with `Last-Event-ID`.

### Watch the queue

Look at `prism.rag.jobs.queue.depth` and `prism.rag.jobs.queue.age` per queue in the dashboard ([Monitoring and health](monitoring-and-health.md)). A growing age means the workers serving that queue cannot keep up: add workers or concurrency. A non-zero `prism.rag.jobs.queue.dead` means jobs were set aside; inspect, re-drive or discard them through `/rag/v1/admin/jobs/dead-letters` or with `prism-rag admin jobs list|redrive|discard` ([Administration](../guide/administration.md)). Raise a queue's concurrency at run time with the setting `jobs.concurrency`.

## Reference

| Key | Default | Effect |
|---|---|---|
| `Prism:Rag:Jobs:Queues:<queue>:Concurrency` | `1` | Jobs of the queue run at once in this host |
| `Prism:Rag:Jobs:Queues:<queue>:VisibilityTimeout` | `00:05:00` | Lease length; renewed at a third |
| `Prism:Rag:Jobs:Retry:BaseDelay` / `MaximumDelay` / `MaximumAttempts` / `Jitter` | `00:00:05` / `00:05:00` / `5` / `0.2` | Retry policy |
| `Prism:Rag:Jobs:ErrorDelay` | `00:00:05` | Wait after the queue failed |
| `Prism:Rag:Jobs:StatisticsInterval` | `00:00:15` | Refresh of the queue metrics |
| `Prism:Rag:Host:ShutdownDrainSeconds` | `30` | Drain window |
| `queue.postgres` `PollInterval` | `00:00:05` | Wait for a notification before looking anyway |
| `queue.postgres` `MaximumLeases` | `10` | Leases a job may have before the reaper sets it aside |
| `queue.postgres` `ReaperInterval` | `00:00:30` | Reaper period |
| `queue.postgres` `EventVisibilityTimeout` | `00:05:00` | How long a subscription's handler holds an event |
| `queue.postgres` `EventRetryDelay` / `EventMaximumRetryDelay` / `EventMaximumDeliveries` | `00:00:01` / `00:05:00` / `20` | Event redelivery |
| `queue.postgres` `EventRetention` | `01:00:00` | How long a delivered event is kept for diagnosis |

The `queue.postgres` settings go under `Prism:Rag:Plugins:JobQueue:Options` (or the `EventBus` or `Leases` port's `Options`, or `Prism:Rag:Plugins:Catalogue:queue.postgres`).

The design's `Prism:Rag:Host:Concurrency:<role>` is the code's `Prism:Rag:Jobs:Queues:<queue>:Concurrency`; the brokers (`queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus`) and the cache and leases on Redis or Valkey (`cache.redis`) are plugins, selected as [Configuration](configuration.md) describes.

## Related

- [Deployment profiles](deployment-profiles.md) · [Monitoring and health](monitoring-and-health.md) · [Configuration](configuration.md)
- [Architecture](../architecture/README.md)
- Low-level design [L11, section 3 (roles and background work)](../../../design/low-level-design/L11-hosting-and-operations.md)
