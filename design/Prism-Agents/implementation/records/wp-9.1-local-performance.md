# WP-9.1 — Performance: local results (not the reference deployment)

**Date:** 2026-12-24 · **Work package:** WP-9.1 ([plan 10](../10-phase-9-release.md)) · **Status of the numbers:** local, not the reference
deployment. They are indicative and judge no budget. Exit criterion 4 of phase 9 needs the run on the reference deployment, which does not
exist yet (section 4).

## 1. Environment

| Item | Value |
|---|---|
| Machine | One Windows 11 workstation, 20 logical processors, 15.5 GiB given to Docker Desktop 29.5.3 (WSL 2) |
| Runtime | .NET 11 (SDK 11.0.100); the budget run in Release, the perf tests in Debug |
| Database | PostgreSQL 17 (`postgres:17-alpine`) in one Testcontainers container on the same machine as the hosts and the load, `max_connections=800`, default settings otherwise |
| Commit | `52ad23eb` with this wave's uncommitted changes |
| Load | Modest by design: Docker Desktop hung earlier under heavy parallel load, so each perf class ran alone, one container at a time |

## 2. Results

| Requirement | Measure | Budget | Local result | Source |
|---|---|---|---|---|
| NFR-PERF-1 | Runtime overhead of a step, in process, in-memory stores (`prism.agents.step.overhead`) | ≤ 10 ms at p95 | p50 1.74 ms, **p95 3.13 ms**, p99 5.32 ms over 3,300 steps; about 400 steps/s on one caller | `Prism.Agents.Benchmarks --report` |
| NFR-PERF-2 | Delay from a streamed update's production to the caller's enumerator | ≤ 5 ms at p95; none late | p50 0.011 ms, **p95 0.024 ms**, p99 0.055 ms over 10,000 deltas; none delivered after a later one | `Prism.Agents.Benchmarks --report` |
| NFR-PERF-3 | 1,000 runs in one process waiting on a model that answers after 10 s | All complete; threads near the processor count | All 1,000 completed in 11.0 s, 1,000 waiting on the model at once; thread pool 4 before, **peak 21** (20 processors) | `ConcurrentRunsTests` |
| NFR-PERF-4 | Store time of a step (journal read, T1, T3, T4, T5), PostgreSQL stores | ≤ 21 ms at p95 (design 02 §12) | p50 9.33 ms, **p95 12.88 ms** over 200 steps | `ReferenceDeploymentStepBenchmark` |
| NFR-PERF-4 | Runtime overhead of a step on the Prism AI Workflow host on PostgreSQL, one run at a time | ≤ 30 ms at p95 | p50 47 to 52 ms, **p95 81 to 162 ms** over 40 steps (two runs) | `TwoInstanceThroughputTests` |
| NFR-PERF-4 | The same with 60 runs started at once | — | p50 about 300 ms, p95 850 to 950 ms over 120 steps: steps queue for the database | `TwoInstanceThroughputTests` |
| NFR-SCL-1 | Throughput with a second instance, 60 runs started at once, a third waiting for an approval | Reported | One worker 2.4 runs/s (60 runs in 24.5 s); two workers 3.2 to 4.0 runs/s (14.8 to 18.6 s), the second worker taking 8 to 22 of the 60 runs; all completed | `TwoInstanceThroughputTests` |
| NFR-SCL-3 | A tenant's admission latency beside a tenant at its quota (eight starters) | ≤ +10% at p95 | p95 2.05 ms alone, 3.76 ms contended (**+84%**) | `TenantFairnessLoadTests` (WP-3.4's test) |
| NFR-SCL-3 | A tenant's step store time beside a tenant running whole runs at its quota (eight starters) | ≤ +10% at p95 | p95 8.66 ms alone, 15.95 ms contended (**+84%**) | `TenantFairnessLoadTests` (new case) |
| — | BenchmarkDotNet, in process, `--job short` (Release): mean time and allocations of one step, and of one delta of a streamed run | For regressions | `StepOverheadBenchmark` 1.35 ms a step (whole step, the instant model and tool included), 181.7 KB allocated a step; `StreamingLatencyBenchmark` 65 µs a delta (a whole streamed run of 50 deltas, divided), 9.7 KB | `Prism.Agents.Benchmarks --filter '*'` |
| — | Connections of the runtime role after the processes stop | Return to baseline | 0 after each phase (58 to 62 during) | `TwoInstanceThroughputTests` |

## 3. Reading the results

- The in-process budgets (NFR-PERF-1, NFR-PERF-2, NFR-PERF-3) hold with a wide margin on this machine.
- The store time of a step (12.9 ms at p95) is within the stores' 21 ms, as WP-3.2 measured.
- **The runtime's overhead of a step on the durable host on PostgreSQL is outside its budget here**, at 47 to 52 ms at the median with one run in
  flight. The stores of Prism-Agents account for about a third of it at most; the rest is spent in Prism AI Workflow's own writes during a step
  (its events, checkpoint and instance), which no instrument of Prism-Agents counts. On the reference deployment the database is on its own
  machine with its own processors, so the number is not a verdict, but it is the measure most at risk: the reference run must break it down
  (finding P-2 below).
- The fairness numbers are dominated by the workstation: eight starters, the database and the measured tenant share one machine, one
  container and one write-ahead log. Nothing in the stores serialises two tenants (WP-3.4: counters, locks and rate buckets are per tenant), and
  both cases rise alike, which points at the shared machine rather than a shared lock. They are judged only on the reference deployment.
- A second worker adds throughput (2.4 to 3.2 to 4.0 runs/s) even on one machine, and takes a share of the runs (NFR-SCL-1).

## 4. Findings

| # | Finding | Disposition |
|---|---|---|
| P-1 | `AgentTestHost` runs the runtime on a fake clock that does not move, so the runtime's step instrument reads 0 ms under it | Not a product defect. The benchmarks compose the test host with `UseTimeProvider(TimeProvider.System)`; noted for anyone measuring with the testing package |
| P-2 | The durable host's step overhead on PostgreSQL (above) has no breakdown: Prism AI Workflow's statements during a step are not instrumented by Prism-Agents | Open, for the reference run: count Prism AI Workflow's round trips per step there (for instance with `pg_stat_statements` on the database machine); if events are written one transaction each, propose batching the events of a step to Prism AI Workflow |
| P-3 | The run projector (`RunProjector.ProjectCoreAsync`) reads every event of the instance from sequence 0 on each projection, so a run's projections cost O(n²) event reads over its life; the store counters show 6.5 projections a step | Open, not fixed here: the event mapper keeps state across events (approval and question views), so reading from the last projected sequence needs the mapper kept per run between projections. It runs off the step's path, in the projection service. Proposed for WP-4.3's owner. *Fixed in the integration pass of 2026-12-24 (third; STATUS.md, section 3):* the projector keeps each run's mapper between projections and reads only the events after the last one it mapped; a projection that fails, a run that ends and a process that restarts read from the first event once (`RunProjectionTests.A_projector_reads_each_event_of_a_run_once_over_its_projections_and_delivers_what_a_fresh_one_does`) |
| P-4 | No missing index or N+1 query in Prism-Agents' own statements was found: every statement of a step costs one round trip (`StepRoundTripTests`), and each list statement uses its index (WP-3.2's reviewed list) | No migration needed |
| P-5 | BenchmarkDotNet 0.15.8 cannot run out of process on .NET 11 (`GetRuntimeVersion not implemented for NotRecognized`) | The program runs it in process (`--inProcess`), which needs no project of its own; revisit when BenchmarkDotNet knows .NET 11 |
| P-6 | A step in process allocates about 182 KB (BenchmarkDotNet's memory diagnoser) | Recorded as the first baseline of the regression comparison; not a budget |

## 5. What remains for the reference run

1. The deployment itself (build/reference-deployment/README.md): two hosts of 4 processors and 8 GiB, PostgreSQL 18 on 4 processors and
   16 GiB on its own machine, `PRISM_AGENTS_REFERENCE_DEPLOYMENT=1`.
2. `build.ps1 bench` there, which enforces every budget: NFR-PERF-1 and NFR-PERF-2 (budget run), NFR-PERF-3 (thread count within four times
   the processors), NFR-PERF-4 (step overhead and store time on PostgreSQL), NFR-SCL-3 (+10% at p95), and a second worker adding throughput.
3. The hour-long load profile at the concurrency of NFR-PERF-3, with a share waiting for approval and two tenants of unequal load; memory and
   connections back to baseline.
4. The breakdown of finding P-2 (P-3 is fixed: the projector reads each event once, since the integration pass of 2026-12-24, third).
5. The report attached to the release, and the weekly pipeline comparing each report with the previous one (`--compare`).
