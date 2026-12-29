# Large-scale validation

**Level:** Advanced · **Status:** Available — the scale suite and its profiles (the platform's work package WP-10.4). The runs below were made on 2026-12-07, on the platform before the re-scope, when a tenant was a *workspace* made through the API; this page calls that unit a tenant. Measured so far at a reduced scale on a workstation only; the runs at the plan's scale (100 million chunks, 10,000 tenants on a dedicated environment, ingestion workers autoscaled to 16) are open, and nothing on this page is a 100-million-chunk result

## In short

Two requirements are about size rather than speed: NFR-SCALE-003 (100 million chunks on a specialised search store, with the retrieval latency of NFR-PERF-001 relaxed by no more than twice: p50 300 ms, p95 800 ms, p99 1,600 ms) and NFR-SCALE-005 (10,000 tenants in one deployment without infrastructure objects of their own). The scale suite proves them with three scenarios that run the same code at any size: a **profile** says how big a run is, from minutes on a laptop to the plan's scale on a dedicated environment. Each scenario writes a report of its gates beside the load runs' ([Performance, load, soak and chaos](performance.md)).

| Scenario | What it does | Gates |
|---|---|---|
| `ScaleSearchScenario` | Writes the scale corpus to a search store through the search port, as the indexer writes, then searches it with the profile's users at once, with the request the retrieval pipeline's recall step sends (both legs, 1,024 candidates a leg, 64 returned, weighted fusion), for questions drawn evenly from the chunks | NFR-SCALE-003: p50 ≤ 300 ms, p95 ≤ 800 ms, p99 ≤ 1,600 ms; no hit of another tenant |
| `ScaleTenancyScenario`, on each store | The tenants of the tenancy corpus write to the one shared collection; the store's objects are counted after the first tenant and after all; pairs of tenants search with each other's questions and datasets, read each other's records by id and scan their own scope; on PostgreSQL, a read without the tenant setting | NFR-SCALE-005: no object added by tenants; NFR-SEC-001: no record of another tenant |
| `ScaleTenancyScenario`, on the platform | The platform's API made the tenants (10,000), as workspaces; the database's objects are counted after one and after all; pairs of tenants ask for each other's dataset with their own API keys; every tenant queues jobs on one queue, the first ten times as many and first, and workers take them | NFR-SCALE-005; NFR-SEC-001; NFR-SCALE-008 at full tenancy: each tenant at least 1/(2N) of the work when the first has finished |
| `ScaleIngestionScenario` | Documents arrive at a sustained rate for the profile's time, the simulated embedding provider answering with a provider's latency, while an autoscaler sets the ingestion workers by the queue's length, as the Scale profile's KEDA object does; the queue's length, its oldest job's age and the workers are sampled every two seconds | The oldest job's age within the profile's bound for the whole run; the workers scaled out; every document ingested |

The search scenario measures the store's time under the platform's own request, through the plugin, not the API: the platform's time around the store (query analysis, the embedding call, filtering, citations) does not grow with the corpus and is measured end to end by `RetrievalLoadScenario` and `RetrievalLatencyBench` ([Performance](performance.md)). Writing 100 million chunks through the ingestion pipeline would measure ingestion, which `ScaleIngestionScenario` measures on its own.

## The generators

**The scale corpus** (`ScaleCorpus`, `ScaleCorpusSpec`) writes each chunk's record from its number and a seed: its tenant, dataset and document, its text, and its vector. Nothing is held per chunk, so a loader takes any range of numbers, many loaders write at once, and 100 million chunks need no more memory than a thousand. The same seed writes the same corpus on every machine. Text is drawn as the reference corpus draws it: words by Zipf's law over a 20,000-word vocabulary and each document's code word in every chunk, so that keyword search meets real text's selectivity. Vectors (`ClusteredVectors`) are not spread evenly over the sphere, as random vectors are and real embeddings are not: every vector leans toward one shared direction (embedding spaces are anisotropic, and unrelated texts are not orthogonal), each document sits near a topic drawn from its tenant's 8 to 64 topics, which are drawn from 4,096 by popularity, and each chunk sits near its document. Two chunks of one document have a cosine of about 0.73, two of one topic about 0.58, two of different topics about 0.15. A question is a chunk's vector moved a little (cosine about 0.89 to its chunk) with the document's code and two of the chunk's rare words, so the report can say how often the chunk a question came from is among the 64 returned.

**The multi-tenant generator** (`TenantPopulation`) makes the tenants: their ids, one to three datasets each, and sizes by Zipf's law, as tenants' sizes are. With 10,000 tenants the largest holds about a tenth of the corpus, the median a few hundredths of a per cent, and every tenant at least one document: documents go to tenants 0, 1, 2… until each has one, then each to a tenant drawn by size along a low-discrepancy sequence, so that any prefix of the corpus is spread as the whole is.

## Profiles

`PRISM_RAG_SCALE_PROFILE` names the profile; `smoke` when unset.

| | `smoke` | `local` | `full` |
|---|---|---|---|
| Search corpus | 20,000 chunks, 200 tenants | 500,000 chunks, 10,000 tenants | 100,000,000 chunks, 10,000 tenants |
| Stores | PostgreSQL, Qdrant | PostgreSQL, Qdrant (Elasticsearch, OpenSearch by `PRISM_RAG_SCALE_STORES`) | Qdrant, Elasticsearch, OpenSearch |
| Searches | 4 users, 20 s | 8 users, 2 min after 30 s | 64 users, 10 min after 2 min |
| Tenancy corpus | 10,000 chunks, 500 tenants | 300,000 chunks, 10,000 tenants | 10,000,000 chunks, 10,000 tenants |
| Platform tenants | 200 | 10,000 | 10,000 |
| Isolation sample | 50 pairs | 200 pairs a store, 100 on the API | 2,000 pairs a store, 100 on the API |
| Fairness | 3 jobs a tenant, 4 workers | 4 jobs a tenant, 8 workers | 4 jobs a tenant, 16 workers |
| Ingestion | 1.5 documents a second for 2 min, workers 1–3 | 1.5 a second for 10 min, workers 1–4 | 20 a second for 1 h, workers 1–16 (the deployment's KEDA) |
| Embedding latency | 2 s a request | 2 s | 0.5 s |
| Queue-age bound | 90 s | 2 min | 5 min |

All vectors have 1,024 dimensions, as the reference corpus's. Variables change a profile:

| Variable | Meaning |
|---|---|
| `PRISM_RAG_SCALE_STORES` | The stores to drive, comma-separated: `postgres`, `qdrant`, `elasticsearch`, `opensearch` |
| `PRISM_RAG_SCALE_CHUNKS`, `PRISM_RAG_SCALE_TENANCY_CHUNKS`, `PRISM_RAG_SCALE_WORKSPACES` | The search corpus's chunks, the tenancy corpus's, and both corpora's tenants |
| `PRISM_RAG_SCALE_SETTINGS` | Settings of the store's plugin for the run, such as `Shards=12;Replicas=1;NumCandidates=400` |
| `PRISM_RAG_SCALE_MEMORY_GB` | The memory limit of a store's container (6 by default; Elasticsearch and OpenSearch get half as heap) |
| `PRISM_RAG_SCALE_SETTLE_MINUTES` | How long the run waits for a store's background indexing (Qdrant's optimiser) before it searches: 30 minutes, 6 hours at `full`. The report says whether the indexing had finished |
| `PRISM_RAG_SCALE_REUSE` | `1` searches a collection that already holds the corpus instead of writing it again: at 100 million chunks the load takes hours |
| `PRISM_RAG_SCALE_POSTGRES`, `PRISM_RAG_SCALE_QDRANT` (with `PRISM_RAG_SCALE_QDRANT_HTTP`), `PRISM_RAG_SCALE_ELASTICSEARCH`, `PRISM_RAG_SCALE_OPENSEARCH` | A server of a dedicated environment instead of a container of the run: a connection string to a database the migrator prepared, or an address |
| `PRISM_RAG_SCALE_INGESTION_RATE` | Another ingestion rate, documents a second |
| `PRISM_RAG_SCALE_AUTOSCALER` | `external` when the deployment's own autoscaler scales the workers; the run then counts the workers the system status lists |
| `PRISM_RAG_SCALE_DATABASE` | For the platform test against a deployment: a connection string that may read the catalogue and the queue's tables |

The platform tests take the load runs' variables for a deployment (`PRISM_RAG_LOAD_TARGET`, the administrator, the simulated model's address; [Performance](performance.md)); without them they start the API host in their own process with PostgreSQL in a container.

## Running on a workstation

```powershell
./build.ps1 build -Configuration Release
$env:PRISM_RAG_SCALE_PROFILE = 'local'
./build.ps1 test-scale -Configuration Release                      # every scenario, the profile's stores
dotnet test --project tests/PrismRag.LoadTests/PrismRag.LoadTests.csproj -c Release --filter-class "*ScaleSearchScenario"
$env:PRISM_RAG_SCALE_STORES = 'qdrant'; $env:PRISM_RAG_SCALE_CHUNKS = '1000000'   # one store, another size
```

Each store runs in a container of its own, named `prismrag-scale-<store>-…` with the label `prismrag.test=scale` and the profile's memory limit, one after the other, and is removed when its test ends; the platform tests start PostgreSQL as the load runs do (`prismrag-load-pg-…`). A run stops when the system drive's free space falls below 20 GiB. Progress of a load goes to `artifacts/perf/scale-<profile>/scale-progress.log`.

## Running at full scale

The full profile needs an environment of its own; a workstation cannot hold it. What it takes, from the bytes a chunk took at the reduced scale (see [Search store tuning](search-tuning.md#sizing-at-100-million-chunks)):

| Part | Estimate | From |
|---|---|---|
| Qdrant | 1.7 TB of disk a copy; 500 to 600 GB of memory a copy across the nodes for the vectors (410 GB as 32-bit floats), the graphs and the payload index; e.g. 8 nodes of 16 processors and 96 GB | 16.6 KB a chunk on disk at 500,000 |
| Elasticsearch | 2.3 TB a copy, 4.6 TB with one replica; 16 primary shards of about 145 GB; 8 data nodes of 64 GB (31 GB heap), whose page cache holds the graphs of the shards searched | 22.8 KB a chunk at 500,000, unmerged |
| OpenSearch | 2.9 TB a copy, 5.8 TB with one replica; as Elasticsearch | 28.7 KB a chunk at 500,000, unmerged |
| The run | A runner of 16 processors and 32 GB next to the stores; 32 writers. At the 1,000 to 1,500 chunks a second one store took here, the load of 100 million takes about a day a store, less with the cluster's write capacity; reuse it with `PRISM_RAG_SCALE_REUSE=1`. Qdrant's optimiser then needs hours (`PRISM_RAG_SCALE_SETTLE_MINUTES`, 6 hours by default at `full`) | The load rates of the reduced runs |
| The platform | The Scale profile (`deploy/kubernetes`) with KEDA's ingestion scaler at 1 to 16 workers, PostgreSQL of 4 processors and 16 GB | NFR reference hardware |

These are estimates for planning the environment, not results.

```bash
# On a runner next to the stores (the stores' settings as the tuning guide gives them).
export PRISM_RAG_SCALE_PROFILE=full
export PRISM_RAG_SCALE_QDRANT=http://qdrant:6334 PRISM_RAG_SCALE_QDRANT_HTTP=http://qdrant:6333
export PRISM_RAG_SCALE_ELASTICSEARCH=http://elasticsearch:9200 PRISM_RAG_SCALE_OPENSEARCH=http://opensearch:9200
PRISM_RAG_SCALE_STORES=qdrant ./build.ps1 test-scale -Configuration Release -Project PrismRag.LoadTests
PRISM_RAG_SCALE_STORES=elasticsearch PRISM_RAG_SCALE_SETTINGS='Shards=16;Replicas=1' ./build.ps1 test-scale -Configuration Release -Project PrismRag.LoadTests
PRISM_RAG_SCALE_STORES=opensearch PRISM_RAG_SCALE_SETTINGS='Shards=16;Replicas=1' ./build.ps1 test-scale -Configuration Release -Project PrismRag.LoadTests
# Search again without writing (each load takes hours):
PRISM_RAG_SCALE_REUSE=1 dotnet test --project tests/PrismRag.LoadTests/PrismRag.LoadTests.csproj -c Release --filter-class "*ScaleSearchScenario"
# The platform's tenancy and the sustained ingestion against the Scale profile (KEDA scales the workers):
export PRISM_RAG_LOAD_TARGET=https://prismrag.example.internal PRISM_RAG_SCALE_AUTOSCALER=external PRISM_RAG_SCALE_DATABASE='Host=…;Database=prismrag;Username=…'
dotnet test --project tests/PrismRag.LoadTests/PrismRag.LoadTests.csproj -c Release --filter-class "*ScaleTenancyScenario" --filter-class "*ScaleIngestionScenario"
```

A run's `PRISM_RAG_SCALE_SETTINGS` are given to the plugin of every store it drives, so run one store a time when they differ, as above. Commit the reports' figures to the results below with the environment's description, and never mix them with the reduced-scale ones.

## Results

All on 2026-12-07, on a workstation, never on the reference hardware: Windows 11, 20 logical processors, 32 GB of memory, Docker Desktop's Linux machine with 15.5 GB; each store in a container of 6 GiB (Qdrant 8 GiB; Elasticsearch and OpenSearch with 3 GiB of heap); a Release build of the branch; another project's containers and another work package's builds ran beside the runs. The reports are `artifacts/perf/scale-local/*.json` of those runs; their figures are copied here.

**What was not run:** 100 million chunks on any store, the 10,000-tenant tenancy run on Elasticsearch and OpenSearch, Azure AI Search (no emulator), and autoscaling beyond four in-process workers. NFR-SCALE-003 is therefore **not demonstrated**; NFR-SCALE-005 is demonstrated at its count of tenants on PostgreSQL, Qdrant and the platform, at a smaller corpus than the plan's.

### `ScaleSearchScenario` — 500,000 chunks, 10,000 tenants, 8 users for 2 minutes

| Store | p50 | p95 | p99 | Largest tenant (30,640 chunks), p50 | Smaller half, p95 | Searches a second | Gates (300 / 800 / 1,600 ms) |
|---|---|---|---|---|---|---|---|
| PostgreSQL | 44 ms | 1,149 ms | 2,172 ms | 706 ms | 44 ms | 31.6 | p50 pass; p95, p99 **fail** |
| Qdrant (optimiser not finished) | 236 ms | 1,308 ms | 1,890 ms | refused (406 of 1,707 searches) | 749 ms | 10.8 | p50 pass; p95, p99 **fail**; refusals |
| Elasticsearch | 184 ms | 3,077 ms | 3,986 ms | 2,598 ms | 179 ms | 9.4 | p50 pass; p95, p99 **fail** |
| OpenSearch | 212 ms | 3,332 ms | 6,053 ms | 2,758 ms | 373 ms | 8.7 | p50 pass; p95, p99 **fail** |

Every search that answered returned the chunk its question was drawn from among its 64, and none returned a record of another tenant. The smoke profile on PostgreSQL (20,000 chunks, 200 tenants): p50 57 ms, p95 133 ms, all gates pass. A first Qdrant attempt at 1,000,000 chunks in 6 GiB loaded at 959 a second and was stopped after its optimiser had worked 80 minutes without finishing. The loads, the bytes a chunk took and what the figures mean for each store are in [Search store tuning](search-tuning.md#what-the-scale-run-measured).

### `ScaleTenancyScenario` — 10,000 tenants

| Where | Tenants | Objects after one tenant and after all | Isolation sample | Fairness | Gates |
|---|---|---|---|---|---|
| PostgreSQL search store | 10,000 with 19,904 datasets, 300,000 chunks | 10 tables, 82 indexes, 9 policies, 17 roles, 4 schemas, 124 functions: unchanged | 200 pairs: 400 searches, 400 reads, 5,280 records scanned, a read without the tenant setting: nothing of another tenant | — | pass |
| Qdrant | as above | 1 collection, 1 shard, 22 payload indexes: unchanged | 200 pairs as above: nothing of another tenant | — | pass |
| The platform (API host, PostgreSQL) | 10,000 made through the API in 264 s (37.9 a second) | 202 tables, 424 indexes, 12 other relations, 71 policies, 17 roles, 4 schemas, 288 functions: unchanged | 100 pairs, each with its own key and dataset: 300 requests for the other's dataset all refused (404 or 403), 100 lists without the other's | 40,036 jobs of 10,000 tenants, 8 workers: when the first had finished its 4 jobs, the smallest had 3 of 30,002 done: 2.0 × 1/(2N); leases p50 190 ms, p95 620 ms | pass |

A first run of the platform test met a server error when eight requests of one session made workspaces at once, in the platform's session store, which left with the re-scope; the test makes each tenant once, a server error failing the run. In the context layer a tenant is an identifier of the credential, and the test's tenancy run on the platform is reworked by C7.4.

### `ScaleIngestionScenario` — 1.5 documents a second for 10 minutes, embedding 2 s a request

The first run (18:44 to 18:54): 900 documents of 8 sections uploaded (none shed), the autoscaler running 2 to 3 in-process workers (2.79 on average in the second half) from the first poll on; the queue held 10 to 28 jobs and its oldest ready job was at most **6.2 s old** (bound 120 s); after the load the queue drained in 0.4 s. Gates: queue age **pass**, scaled out to 3 **pass**, documents not ingested **fail**: 8 documents failed, each when the autoscaler removed a worker that was ingesting it (its embedding call met the host's provider clients already disposed: "This resilience pipeline has been disposed"; WP-10.4's record, Open), and 10 were still in flight when that run's test read the counts (the test now waits for every document to end).

Two later runs on the same machine, under the load of other builds, failed before their reports: the API host and the workers of the run share one process and so one pool of 100 database connections, which 200 uploads in flight exhausted, and in one of them PostgreSQL's server process exited. They measured nothing and are not counted.

## See also

- [Search store tuning](search-tuning.md) — shards, replicas, index parameters and tenant placement, from these results
- [Performance, load, soak and chaos](performance.md) — the load suites, whose harness the scale suite uses
- [Sizing](../deploy/sizing.md) — the starting figures for each profile
