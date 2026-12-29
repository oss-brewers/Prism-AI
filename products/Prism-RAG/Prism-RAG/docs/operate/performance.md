# Performance, load, soak and chaos

**Level:** Intermediate → Advanced · **Status:** Available — the suites, their profiles and gates, on the context layer (C7.4): answers on `POST /rag/v1/answers`, `corrective` with one round and a template test under load. A `graph` local scenario needs a compiled graph of the reference corpus and is not written yet; the requirements' results are recorded when the suites run

## In short

Four suites prove the quality requirements of the [system requirements](../../../design/product/requirements/system-requirements.md) (RAG-PERF, RAG-SCALE, RAG-REL): the **load scenarios** (latency, throughput, scale, fairness, bursts, streams), the **benchmarks** (the same paths without contention, compared with a stored baseline), the **soak** (a mixed workload for an hour or 72 hours, watching memory and handles) and the **chaos** suite (hosts and dependencies killed, paused and cut off while work goes on). Each scenario is gated on its requirement's target and writes a report. One set of code runs at every size: a **profile** says how big a run is, from a few minutes on a laptop to the reference corpus on the Scale profile.

## The suites

| Target | Tier | What it runs | Requirements |
|---|---|---|---|
| `./build.ps1 test-load` | `Category=Perf` | Every load scenario and benchmark of `tests/PrismRag.LoadTests`, and the other projects' `Perf` tests (`SearchPerformanceTests`, the R4 load scenarios, the parsing throughput benchmarks), without coverage | NFR-PERF-001…005, 010; RAG-PERF-6, 7; NFR-SCALE-001, 002, 006, 008, 009 |
| `./build.ps1 bench` | `Category=Perf`, classes ending in `Bench` | The benchmarks, then their figures against the runner's baseline: more than 15 % worse fails | NFR-PERF-001, 002, 004, 010, 011 |
| `./build.ps1 test-soak` | `Category=Soak` | The soak | No upward memory or handle trend; errors within budget |
| `./build.ps1 test-chaos` | `Category=Chaos` | `PlatformChaosTests` and `RollingUpgradeUnderLoadTests` on the Standard Compose profile | NFR-AVAIL-002…006, 009 |

Run them with `-Configuration Release`: a Debug build measures the JIT's unoptimised code.

### The load scenarios and benchmarks

| Class | Measures | Gate |
|---|---|---|
| `RetrievalLoadScenario` | Hybrid retrieval of the reference corpus (64 candidates, no reranker) by the profile's users at once | NFR-PERF-001: p50 ≤ 150 ms, p95 ≤ 400 ms, p99 ≤ 800 ms |
| `ChatLoadScenario` | A streamed answer of `POST /rag/v1/answers` on the reference corpus, with a simulated model behind Prism Gateway whose first token takes 800 ms | RAG-PERF-6: first content event after the model's first token p95 ≤ 300 ms; NFR-PERF-002: time before the model p95 ≤ 600 ms; 003: time to first token p95 ≤ 2.5 s; 004: relay delay per token p95 ≤ 5 ms |
| `ManagementApiLoadScenario` | Datasets, documents, templates and API keys listed and read, and a dataset pinning the corpus's template created, read, changed with `If-Match` and deleted | NFR-PERF-005 (RAG-PERF-2): p95 ≤ 200 ms |
| `CorrectiveLoadScenario` | The same question as `hybrid`, as `corrective` that grades once, and as `corrective` with one round; the simulated model grades every passage irrelevant and rewrites the query, so the round runs | RAG-PERF-7: the round's p95 over grading once ≤ two model calls and a hybrid retrieval; each form's cost over `hybrid` noted |
| `TemplateTestLoadScenario` | `POST /rag/v1/templates:test` of the corpus's ingestion template on a document's text by the profile's users; a tenant runs 20 tests a minute, so most are refused with 429 | No target: the admitted tests' latency and the refusals are reported; any other failure fails the scenario |
| `IngestionThroughputBench` | Text PDFs ingested by one worker, the embedding model answering at once | NFR-PERF-010: ≥ 60 pages a minute |
| `PdfLayoutThroughputBench` | Layout-aware parsing on the processor, with the layout assets | NFR-PERF-011: ≥ 6 pages a minute scanned, ≥ 20 digital |
| `HorizontalScaleScenario` | Retrieval throughput at each API count, and a backlog's drain rate at each worker count | NFR-SCALE-001: linear within 15 % to 8 API hosts; 002: within 20 % to 16 workers |
| `FairnessScenario` | The tenants of the multi-tenant corpus submit backlogs to one saturated worker, the first all of its backlog before the others | NFR-SCALE-008: each tenant gets at least 1/(2N) |
| `BurstScenario` | A steady mix of retrievals, reads and uploads at the rate limit, then ten times as much | NFR-SCALE-009: no server error; every 429 with `Retry-After`; memory within the limit |
| `ConcurrentStreamsScenario` | The profile's streams opened at once and held open by the model | NFR-SCALE-006: every stream held to its end; ≥ 1,000 open on one API host |
| `RetrievalLatencyBench`, `ChatOverheadBench` | Retrieval and an answer for one caller, without contention | NFR-PERF-001, 002, 004; RAG-PERF-6 |
| `SoakScenario` (`Category=Soak`) | Ten retrievals, four answers, five reads and one upload in every twenty steps, for the soak time | Memory and handles rise by at most a tenth of their median after the warm-up; at most 0.1 % of requests fail |

How the answer figures are taken: the simulated model records when each request arrives and when it writes each token, on the same clock as the client, so the platform's time before the model is the model's receipt less the client's send, and the relay delay of a token is the client's read less the model's write.

### The chaos suite

`PlatformChaosTests` and `RollingUpgradeUnderLoadTests` start the Standard profile from the images of `./build.ps1 images`, with PostgreSQL, Qdrant (search), the S3-compatible object store (files) and NATS (the queue's broker) in containers of their own, two API replicas and two workers. Every container carries the label `prismrag.test=chaos` and a memory limit, the Compose project is the run's own, and the tests act only on containers of that project.

| Test | Fault | What must hold |
|---|---|---|
| An API replica killed during uploads | `docker kill` of one API replica | Every upload the API accepted is ingested (NFR-AVAIL-002) |
| A worker killed during ingestion | `docker kill` of one worker | Its jobs are taken over when their lease runs out; each document is ingested once (002, 003) |
| The parser host killed during rendering | The worker's parser host processes killed for 15 s, from a container in the worker's process namespace | The work is retried and every document is ingested (003) |
| The database paused | `docker pause` of PostgreSQL | Requests end within their time limit; readiness reports it; everything works again after |
| The search store paused | `docker pause` of Qdrant | The management API answers in time; search comes back after (006) |
| The object store paused | `docker pause` of the object store | The management API answers; an upload fails rather than keeping a file it could not store; uploads work again after (006) |
| The broker paused | `docker pause` of NATS | Uploads are accepted and the management API answers; what was accepted is ingested once the broker is back (003, 006) |
| A worker cut off the network | `docker network disconnect` of one worker | Its jobs are taken over; each document is ingested once (002, 003) |
| A worker stopped | `docker stop` with a 45 s grace | It ends within 30 s by itself; its work completes elsewhere (005) |
| A poison job | A job no handler can read, written to the queue's table | It is set aside after its attempts with its error, and a re-drive runs it again (009) |
| Replicas replaced under load | Each API replica in turn taken out of the client's pool, restarted with its grace, put back | No request fails; a stream is cut only with an event id to resume from (004) |

The version change of a rolling upgrade, with the migration step before it, is the [upgrade test](../deploy/upgrade.md#how-an-upgrade-is-tested).

## Profiles

`PRISM_RAG_LOAD_PROFILE` names the profile; `smoke` when unset.

| | `smoke` | `weekly` | `release` |
|---|---|---|---|
| Reference corpus | 150 documents of 24 sections | 10,000 documents, 2 million chunks, 1,024 dimensions | as weekly |
| Multi-tenant corpus | 4 tenants of 12 documents | 50 tenants of 40,000 chunks | as weekly |
| Phases | 5 s warm-up, 30 s measured, 8 users | 1 min warm-up, 10 min measured, 64 users | as weekly |
| Streams | 100, held 20 s | 1,000, held 2 min | as weekly |
| Replicas | API 1–2, workers 1–2 | API 1, 2, 4, 8; workers 1, 2, 4, 8, 16 | as weekly |
| Burst | 5 a second, then 50 | 50 a second, then 500 | as weekly |
| Soak | 5 min, a sample each 10 s | 1 h, a sample each minute | 72 h, a sample each 5 min |
| Gates not enforced | Scale efficiency and 1,000 streams per host, which one machine cannot show: reported | none | none |

On GitHub's shared runners (`RUNNER_ENVIRONMENT` is `github-hosted`) the speed targets, NFR-PERF-001 to 010, are reported as well, whatever the profile: such a machine's speed changes from run to run. Every other gate stays enforced there. The targets are enforced everywhere else, and the reference hardware decides whether they are met.

`PRISM_RAG_LOAD_SOAK` sets another soak time (`02:00:00`), and `PRISM_RAG_LOAD_CORPUS` another single-tenant corpus: `r1` (100,000 chunks, the MVP's figure of roadmap E1-3) or `postgres-scale` (5 million chunks, at which the PostgreSQL search store must still meet NFR-PERF-001: NFR-SCALE-004).

The generator writes synthetic text whose words follow the long tail of real text (a vocabulary of 20,000 words drawn by Zipf's law): function words in every chunk, the rare words a question names in few. A corpus whose every word is common would make keyword search match nearly every chunk, which no real corpus does.

## Running on this machine

```powershell
./build.ps1 build -Configuration Release
./build.ps1 test-load -Configuration Release          # every scenario, the smoke profile: about half an hour
./build.ps1 test-soak -Configuration Release          # five minutes
./build.ps1 bench -Configuration Release
dotnet test --project tests/PrismRag.LoadTests/PrismRag.LoadTests.csproj -c Release --filter-class "*RetrievalLoadScenario"
./build.ps1 images; ./build.ps1 test-chaos -Configuration Release
```

Without `PRISM_RAG_LOAD_TARGET`, a run starts the API host in its own process on ports of the machine, as replicas of one deployment: PostgreSQL with `pgvector` in a container named `prismrag-load-pg-…` (label `prismrag.test=load`, 6 GiB), the PostgreSQL search store, queue, events and leases, the Data Protection secret store, files in a temporary folder, and the simulated model on the loopback address. API replicas serve the API only; worker replicas run ingestion.

Each scenario writes `artifacts/perf/<profile>/<scenario>.json` (its gates, measured values and the figures behind them) and adds a line a gate to `artifacts/perf/<profile>/summary.md`. PostgreSQL's statements slower than 250 ms are written to `postgres-slow.log` beside them when the run ends; with `PRISM_RAG_LOAD_EXPLAIN=1` their plans as well. `RetrievalLatencyBench` notes the retrieval trace's step times.

## Running against a deployment

The weekly and release profiles drive a deployment of the Scale profile on the reference hardware. The run then starts only the simulated model, on the runner, which the deployment must reach.

| Variable | Meaning |
|---|---|
| `PRISM_RAG_LOAD_TARGET` | The API's base address, behind its balancer |
| `PRISM_RAG_LOAD_MODEL_PORT`, `PRISM_RAG_LOAD_MODEL_URL` | The port the simulated model listens on, and its base address as the deployment reaches it, such as `http://load-runner.internal:8090/v1`, which a Prism Gateway connection of the deployment names, with `simulated-chat` and `simulated-embed` as its default chat and embedding models and the embedding model's width in the gateway's catalogue, as the in-process run sets them. The deployment's `Prism:Rag:Http:Outbound:AllowedHosts` must name its host |
| `PRISM_RAG_LOAD_ADMIN_TOKEN`, `PRISM_RAG_LOAD_TENANT` | A platform administrator's access token from the deployment's identity provider, valid in the tenant named, in which the run makes its keys and datasets |
| `PRISM_RAG_LOAD_CONTAINERS` | The containers whose memory and handles the burst and the soak sample, comma-separated (read through `docker stats`, and the descriptors under `/proc` where the runner may read them) |
| `PRISM_RAG_LOAD_SCALE_COMMAND` | The command that sets a role's replicas, with `{role}` (`api` or `worker`) and `{replicas}` in it |
| `PRISM_RAG_BENCH_RUNNER` | The runner's name, whose baseline `bench` compares with |

Scale commands, as examples:

```text
docker compose -p prismrag -f deploy/compose/standard/compose.yaml up -d --wait --no-recreate --scale {role}={replicas}
d=$([ {role} = api ] && echo prismrag-api || echo prismrag-worker-ingestion); kubectl -n prismrag scale deployment/$d --replicas={replicas} && kubectl -n prismrag rollout status deployment/$d
```

On Kubernetes the API's autoscaler and the ingestion workers' KEDA object would undo a scale: pause them for the run, or set their minimum and maximum to the replicas wanted.

A run on a deployment reuses what an earlier run ingested: the reference corpus goes into a dataset named after it, and a dataset that holds every document already is used as it is. Each run's own datasets (throughput, scale, fairness, burst, soak) are deleted at its end.

## Benchmarks and baselines

`bench` compares each measured gate of the benchmarks' reports with `tests/perf/baselines/<runner>.json`, and fails on a figure more than 15 % worse (design 10 §9). A runner without a baseline is compared with nothing. After a reviewed change that moves a figure, `./build.ps1 bench -Configuration Release -Update` makes the run's figures the runner's baseline; commit the file with the change.

## Pipelines

`.github/workflows/performance.yml` runs on Saturdays and when dispatched, never on a push:

| Job | Runs | Where |
|---|---|---|
| `load` | `test-load`, then `bench`, with the profile the dispatch names (`weekly` on the schedule) | The runner `PRISM_RAG_PERF_RUNNER` names, against `PRISM_RAG_LOAD_TARGET`; without a target, the smoke profile on a hosted runner |
| `chaos` | `images`, then `test-chaos` | A hosted runner |
| `soak` | `test-soak`: an hour weekly; before a release, dispatched with the profile `release` for 72 hours | The runner `PRISM_RAG_PERF_RUNNER` names; a hosted runner allows six hours at most |

The repository's variables (`PRISM_RAG_LOAD_TARGET`, `PRISM_RAG_LOAD_MODEL_URL`, `PRISM_RAG_LOAD_MODEL_PORT`, `PRISM_RAG_LOAD_CONTAINERS`, `PRISM_RAG_LOAD_SCALE_COMMAND`, `PRISM_RAG_LOAD_TENANT`, `PRISM_RAG_PERF_RUNNER`, `PRISM_RAG_BENCH_RUNNER`) and the secret `PRISM_RAG_LOAD_ADMIN_TOKEN` configure it. The reports are the workflow's artifacts, and each job's summary shows the gates. The nightly pipeline runs `bench` and `test-chaos` as well.

## See also

- [Large-scale validation](scale-validation.md) — the scale suite (`test-scale`): 100 million chunks, 10,000 tenants, autoscaled ingestion
- [Scaling and resilience](scaling-and-resilience.md) — what the tests exercise
- [Sizing](../deploy/sizing.md) — the starting figures the measured ones refine
- [Building and testing](../contributing/building-and-testing.md) — every build target
