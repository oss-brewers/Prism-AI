# The reference deployment

Every performance budget of Prism-Agents refers to one deployment, defined in design 13, section 9, so that a number always means the same
thing. The budgets are in [budgets.json](budgets.json). The plan's work package is WP-9.1.

| Part | Definition | State |
|---|---|---|
| The hosts | Two instances of a host with the Prism AI Workflow host, 4 processors and 8 GiB each, Linux x64 | To come: no such machines yet |
| The store | PostgreSQL of the newest supported version (18), 4 processors and 16 GiB, on the same network and not on the hosts | To come |
| The model | A simulated model with a fixed latency that streams at a fixed rate, so that the runtime's own time is what is measured | In code: the scripted models of the benchmarks and the perf tests |
| The load | Sustained runs at the concurrency of NFR-PERF-3 for an hour, a share of them waiting for approval, and two tenants of unequal load (NFR-SCL-3) | In code at a modest scale (below); the hour-long run waits for the machines |

## What exists now

- **`tests/Prism.Agents.Benchmarks`**, a console program, not a test project:
  - `--report <file>`: the budget run. NFR-PERF-1 is the runtime's own instrument `prism.agents.step.overhead` (a step's time less its
    time in the model and in tools) over runs of ten tool steps and an answer, in process with the in-memory stores. NFR-PERF-2 is the delay
    from a streamed update's production to its arrival at the caller's enumerator, with no update delivered after a later one. It writes the
    report: the budgets, the results at their percentiles, the environment and the commit.
  - `--compare <previous> <current>`: fails when a measure is more than 15% slower than in the previous report (the weekly pipeline).
  - Anything else goes to BenchmarkDotNet: `StepOverheadBenchmark` and `StreamingLatencyBenchmark`, for regressions of the mean and the
    allocations.
- **Perf tests**, tagged `Category=Perf`, which report their numbers everywhere and enforce their budgets only where
  `PRISM_AGENTS_REFERENCE_DEPLOYMENT=1` is set:
  - `tests/Prism.Agents.IntegrationTests`: `ReferenceDeploymentStepBenchmark` (the store time of a step, NFR-PERF-4 and design 02,
    section 12) and `TenantFairnessLoadTests` (NFR-SCL-3: admission and the store time of a step, beside a tenant at its quota).
  - `tests/Prism.Agents.DurabilityTests`: `ConcurrentRunsTests` (NFR-PERF-3: 1,000 runs waiting on a model that answers after ten seconds)
    and `TwoInstanceThroughputTests` (NFR-SCL-1 and NFR-PERF-4: the load profile on the Prism AI Workflow host on PostgreSQL, one run at a
    time, then on one worker and on two, a third of the runs waiting for an approval).

```powershell
./build.ps1 bench                                   # the budget run, then the perf tests (PostgreSQL in a container)
dotnet run -c Release --project tests/Prism.Agents.Benchmarks -- --filter '*' --job short
```

On a workstation the PostgreSQL container shares the machine with the hosts and the load, so its numbers are indicative only. The latest
local results, and what remains for the reference run, are in
[records/wp-9.1-local-performance.md](../../../../design/Prism-Agents/implementation/records/wp-9.1-local-performance.md).

## What the reference run must do

1. Provision the machines above, with PostgreSQL 18, and set `PRISM_AGENTS_REFERENCE_DEPLOYMENT=1` and `PRISM_AGENTS_POSTGRES_IMAGE` or a
   connection to the database machine.
2. Run `./build.ps1 bench`, which then enforces every budget, and attach `results/report.json` and the perf tests' output to the release.
3. Run the load profile for an hour at the concurrency of NFR-PERF-3 with two tenants of unequal load, and check that every run completes, that
   errors stay within the allowed rate, and that memory and connections return to their baseline.
