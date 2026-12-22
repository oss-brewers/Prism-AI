# Search store tuning

**Level:** Advanced · **Status:** Available — the settings and the guidance (WP-10.4, release R5). The figures are from runs at a reduced scale on a workstation ([Large-scale validation](scale-validation.md)); the 100-million-chunk run on a dedicated environment is still to be made, and this page says where its figures will replace an estimate

## In short

Every search store keeps the chunks of all workspaces in one shared collection per vector width (`chunks_d1024` for 1,024 dimensions; [ADR-007](../../../design/09-architecture-decision-records.md)), and every search names its workspace. So a store's object count does not grow with tenants: the scale run put 10,000 workspaces on each store and counted the same tables, indexes, collections and shards after the first workspace as after the last. What does grow is the data: at 1,024 dimensions a chunk's vector is 4 KiB as 32-bit floats, before any index, so 100 million chunks are 400 GB of vectors alone. Tuning at scale is about three things: keeping the vector index of the workspaces being searched in memory, placing each workspace where a search reads as little as possible besides it, and sizing shards and replicas for the corpus and the queries.

The settings below are each plugin's, under `PrismRag:Plugins:Catalogue:<plugin>:<Setting>` (environment variables `PrismRag__Plugins__Catalogue__<plugin>__<Setting>`); [Configuration options](../reference/options.md) lists every one with its range. Settings marked *new collection* apply when a collection is created: to change them on a deployment, rebuild the index into a new collection (`prismrag admin search rebuild`, [Backup and restore](backup-and-restore.md)).

## What the scale run measured

Measured on 2026-12-07 at a **reduced scale on a workstation**: 500,000 chunks of 1,024 dimensions over 10,000 workspaces (the largest 30,640 chunks, the median 20), written through the search port by six writers, then searched by eight users for two minutes with the recall step's request (both legs, 1,024 candidates a leg, 64 returned with every field). The machine: Windows 11, 20 logical processors, 32 GB of memory, Docker Desktop's Linux machine with 15.5 GB, each store in a container of 6 GiB (Qdrant 8 GiB; Elasticsearch and OpenSearch with 3 GiB of heap), on the system disk, while another project's containers and another build ran beside it. **These are not 100-million-chunk figures**, nor figures of the reference hardware.

| Store | Written a second | On disk | A chunk on disk | p50 | p95 | p99 | Largest workspace, p50 | Smaller half of the workspaces, p95 | Searches a second | NFR-SCALE-003 gates (2× NFR-PERF-001) |
|---|---|---|---|---|---|---|---|---|---|---|
| PostgreSQL 17, `pgvector` (8 partitions) | 677 | 10.3 GB (8.1 GB of relations) | 20.6 KB (16.3 KB) | 44 ms | 1,149 ms | 2,172 ms | 706 ms | 44 ms | 31.6 | p50 passes; p95, p99 fail |
| Qdrant 1.20 | 1,450 | 8.3 GB | 16.6 KB | 236 ms | 1,308 ms | 1,890 ms | every search refused (see below) | 749 ms | 10.8 | p50 passes; p95, p99 fail; 406 of 1,707 searches refused |
| Elasticsearch 9.2 (1 shard, 0 replicas) | 1,119 | 11.4 GB | 22.8 KB | 184 ms | 3,077 ms | 3,986 ms | 2,598 ms | 179 ms | 9.4 | p50 passes; p95, p99 fail |
| OpenSearch 3.3 (1 shard, 0 replicas) | 995 | 14.4 GB | 28.7 KB | 212 ms | 3,332 ms | 6,053 ms | 2,758 ms | 373 ms | 8.7 | p50 passes; p95, p99 fail |

In every store the chunk a question was drawn from was among the 64 returned for every search that answered, and no search returned a record of another workspace. What the figures say:

- **Small workspaces are fast on every store** (p95 44 to 749 ms for the smaller half); the tail is the large workspaces, where both legs gather 1,024 candidates with their vectors and fields. That is the first lever at scale: `PrismRag:Retrieval:Pipeline:DenseTopK` and `LexicalTopK` (1,024 each by default) bound what every search reads. A lower value was not measured here; measure it on your corpus with `RetrievalLoadScenario` before changing it, as it changes what the reranker sees.
- **Memory decides.** Each store held 8 to 14 GB of data in a 6 to 8 GiB container: the graphs of the workspaces being searched did not all stay in memory. Size memory for the vector index of the hot workspaces first (below).
- **Qdrant** wrote fastest, but its optimiser was still building the workspaces' graphs 30 minutes after the load (status yellow; a first attempt at a million chunks in 6 GiB had not finished after 80 minutes), and it refused every search of the largest workspaces as larger than the gRPC client's message limit: each leg read its 1,024 candidates with their vectors and payloads. The plugin now reads a leg's candidates without either and reads in full only the page it returns (WP-5.13's record, *Found later*); the run was not repeated. Give it memory for its vectors plus a third, and let the optimiser finish before a deployment takes traffic.
- **Elasticsearch and OpenSearch** searched 67 and 46 segments, each with its own graph, as the load left them (no merge), with half their container as heap: a merge after a bulk load, and memory beyond the heap for the graphs, are the levers. OpenSearch took the most disk, Elasticsearch next: both keep the source.
- **PostgreSQL** answered the most searches and the smaller half fastest, but 500,000 chunks took 16 KB of relations each, and its largest workspace's p50 was 706 ms. It is the store for up to the 5 million chunks of NFR-SCALE-004, not for 100 million.

The tenancy runs put 10,000 workspaces (19,904 datasets, 300,000 chunks) on PostgreSQL and Qdrant: the objects after the last workspace were those after the first (PostgreSQL: 10 tables, 82 indexes, 9 policies, 17 roles, 4 schemas, 124 functions; Qdrant: 1 collection, 1 shard, 22 payload indexes), and the isolation sample (200 pairs: 400 searches, 400 reads by id, 5,280 records scanned, and on PostgreSQL a read without the workspace setting) saw no record of another workspace. Elasticsearch and OpenSearch keep one index per collection, whose shards do not change with workspaces either; their tenancy run is part of the full-scale run.

What the table does **not** say: how these stores answer at 100 million chunks. Latency is not extrapolated from these runs: an HNSW search grows slowly with the size of a graph as long as the graph is in memory, and then sharply once it is not, so the figure at 100 million chunks depends on the memory of the environment far more than on the trend between two small sizes. Storage is extrapolated, linearly, in the sizing section below, because it is linear.

## Sizing at 100 million chunks

Storage grows linearly with chunks, so it is extrapolated from the bytes a chunk took on disk above (one copy, before replicas; the reduced-scale runs did not merge or optimise, so these are upper figures):

| Store | A chunk on disk (measured at 500,000) | 100 million chunks, one copy | Memory to keep the vectors resident |
|---|---|---|---|
| PostgreSQL | 20.6 KB | about 2.1 TB | not a target beyond NFR-SCALE-004's 5 million |
| Qdrant | 16.6 KB | about 1.7 TB | about 410 GB of 32-bit vectors, plus the graphs and payload index: plan 500 to 600 GB across the nodes |
| Elasticsearch | 22.8 KB | about 2.3 TB | the graphs of the shards searched; about 410 GB of vectors outside the heap |
| OpenSearch | 28.7 KB | about 2.9 TB | as Elasticsearch |

A replica doubles disk and memory. With 1,024 dimensions, quantised or narrower vectors (a model of 768 or 512 dimensions) shrink every figure in proportion; the plugins keep full precision today.

## PostgreSQL (`search.postgres`)

The default store (ADR-007's shared tables, row-level security as the second isolation layer). Designed for corpora up to the 5 million chunks of NFR-SCALE-004; beyond that, use a specialised store.

| Setting | Default | What it does at scale |
|---|---|---|
| `Partitions` (*new collection*) | 8 | Hash partitions of the collection by workspace: **tenant placement**. A workspace's records all lie in one partition, and a search reads only that partition's indexes, so more partitions make each HNSW graph a search walks smaller. Each partition has its own graph and its own text indexes; 32 to 64 suit tens of millions of chunks over thousands of workspaces |
| `HnswM` (*new collection*) | 16 | Links of each node. 16 suits 1,024 dimensions; 24 to 32 raise recall for a large partition at the cost of index size and build time |
| `HnswEfConstruction` (*new collection*) | 64 | Candidates considered while building. 100 to 200 give a better graph for a large corpus; the build is slower |
| `HnswEfSearch` | 100 | Candidates a dense search considers, raised to the K asked for (1,024 by the retrieval pipeline's default, `PrismRag:Retrieval:Pipeline:DenseTopK`). Lowering `DenseTopK` is the strongest lever on dense-leg latency |
| `StatementTimeout` | 30 s | The longest a search may run |

The database itself: `shared_buffers` a quarter of memory and the rest left to the operating system's cache, so that the HNSW indexes of the partitions being searched stay in memory; `maintenance_work_mem` of 1 GB or more for building indexes; at least 1 GB of `/dev/shm` in a container for parallel scans (the Standard profile sets it); `max_wal_size` sized to the write rate of a bulk load. The search tables share the database with the platform's: at this size, give the search store a database server of its own (`ConnectionString`).

Measured: 500,000 chunks in 8 partitions, 6 GiB: p50 44 ms, p95 1,149 ms; the largest workspace (30,640 chunks) p50 706 ms. A workspace's records all sit in its partition, so a large workspace shares its partition's graph with an eighth of the other workspaces at 8 partitions; raise `Partitions` before the corpus grows, as it applies to a new collection only.

## Qdrant (`search.qdrant`)

The workspace is the collection's tenant key: its payload index on `workspace_id` is marked `is_tenant`, so Qdrant keeps each workspace's points together on disk, and the plugin builds **no graph over all workspaces** (`HnswM=0`) but one per workspace (`PayloadM`). A search filters on its workspace first and walks that workspace's own graph: tenant placement is Qdrant's, by the tenant key.

| Setting | Default | What it does at scale |
|---|---|---|
| `HnswM` (*new collection*) | 0 | Links of the graph over all workspaces; 0 builds none, as every search names its workspace. Leave it at 0 |
| `PayloadM` (*new collection*) | 16 | Links of each workspace's own graph. 16 at 1,024 dimensions; raise for workspaces of millions of chunks |
| `HnswEfConstruct` (*new collection*) | 100 | Candidates considered while building |
| `HnswEf` | 128 | Candidates a dense search considers, raised to the K asked for |
| `Timeout` | 30 s | The longest a call may take; raise it for bulk loads |

A workspace below Qdrant's indexing threshold (10,000 KB of vectors, about 2,500 chunks at 1,024 dimensions) has no graph and is searched exactly, which for so few points is as fast. Shards and replicas are Qdrant's own: the plugin creates the collection with the cluster's defaults (one shard per node at creation in a cluster), and does not yet set `shard_number` or `replication_factor` (open in WP-10.4's record). In a cluster, create the collection after every node has joined, and set the replication factor on the cluster (`PUT /collections/<name>/cluster` to replicate shards). Keep vectors in memory (Qdrant's default) while they fit; beyond that, quantisation is the next lever and is not set by the plugin.

Measured: 500,000 chunks loaded at 1,450 a second, the optimiser not finished 30 minutes later in 8 GiB; at a million chunks in 6 GiB it had not finished after 80 minutes. A search of a small workspace answered within 749 ms at p95 while the optimiser ran.

## Elasticsearch (`search.elasticsearch`) and OpenSearch (`search.opensearch`)

One index per collection under `IndexPrefix`, shared by every workspace, whose documents are **routed by workspace**: a workspace's documents all lie in one shard, and a search is sent only to that shard (`routing` on every request). Tenant placement is the routing.

| Setting | Default | What it does at scale |
|---|---|---|
| `Shards` (*new collection*) | 1 | Primary shards. Size them to 20 to 50 GB each, vectors included: at 1,024 dimensions about 4.5 to 6 KiB a chunk, so 5 to 10 million chunks a shard, 10 to 20 shards for 100 million. With routing, a search reads one shard, so more shards do not slow a search; they spread a large tenant's neighbours less evenly, which a workspace of more than one shard's worth would need `index.routing_partition_size` for (not set by the plugin) |
| `Replicas` (*new collection*) | 1 | Replicas of each shard: query throughput and availability. One for availability; more for query load |
| `NumCandidates` | 200 | Candidates the vector index considers on a shard, at least the K asked for. The retrieval pipeline asks for 1,024 a leg; lowering `DenseTopK` lowers it |
| `HnswM` (*new collection*) | 16 | Links of each node of the graph |
| `HnswEfConstruction` (*new collection*) | 100 | Candidates considered while building |
| `RefreshOnWrite` | `true` | Whether a write waits until it is searchable. Keep it on in service (the platform reads its writes); a bulk load or a rebuild runs faster with it off and a refresh at the end |
| `WriteBatch` | 500 | Records a bulk request writes |

The engine: give the JVM half the memory and at most about 31 GB; the other half is the operating system's cache, where the vector graphs must fit (the vectors are kept full-precision in the graph, about 4 KiB a chunk at 1,024 dimensions, plus the source). After a bulk load, merge segments (`POST /<index>/_forcemerge?max_num_segments=1` on a quiet index) so that a search walks fewer graphs.

Measured: 500,000 chunks in one shard without replicas, 3 GiB of heap in a 6 GiB container: Elasticsearch p50 184 ms and p95 3,077 ms over 67 segments, OpenSearch p50 212 ms and p95 3,332 ms over 46. The largest workspace's p50 was 2.6 to 2.8 s: its documents are routed to one shard, whose graph the search walks with a filter to the workspace.

## Azure AI Search (`search.azure-ai-search`)

One index per collection with filterable scope fields; a workspace's records are filtered, not routed (the service has no routing). Partitions and replicas are the service's own, set on the service, not by the plugin: a partition holds a fixed amount of vector storage per tier, so 100 million chunks of 1,024 dimensions need a tier and partition count whose vector quota holds about 400 GB, or a narrower embedding model. `HnswM` (4 to 10, default 4), `HnswEfConstruction` (default 400) and `HnswEfSearch` (default 500) are the vector profile's; `Exhaustive=true` compares every vector of the filter's records, exact and slow on a large index. There is no emulator, so the scale run could not measure it; the full-scale run names a service with `PRISMRAG_SCALE_AZURE…` once the scenario drives it (open).

## The VectorData bridge (`search.vectordata`)

A bridge to `Microsoft.Extensions.VectorData` connectors with reduced capabilities and no keyword leg. Its scale is the connector's; it is not a store for 100 million chunks, and the scale run does not drive it.

## See also

- [Large-scale validation](scale-validation.md) — how the figures were measured and how to run the full scale
- [Sizing](../deploy/sizing.md) — the starting figures for each profile
- [Configuration options](../reference/options.md) — every setting with its range
