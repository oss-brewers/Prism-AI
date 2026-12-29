# Sizing

**Level:** Intermediate · **Status:** Available — starting points for the profiles; the load and soak suites measure them on the reference hardware ([Performance, load, soak and chaos](../operate/performance.md))

## In short

Parsing is the heavy work: the worker and its parser processes need the memory, the API needs little. PostgreSQL grows with the chunks you index, and with the entity, community and claim records of compiled knowledge, which add a few per cent. Model spend is Prism Gateway's to meter: embedding dominates ingestion, then enrichment and extraction where a template has them. The figures below are where to start; watch the queue's depth and age and the hosts' memory, then adjust.

## Starting points

| Profile | Application | PostgreSQL | Disk |
|---|---|---|---|
| Minimal (≈ 1 M chunks) | 4 processors, 8 GiB for the one container | 2 processors, 4 GiB | 50 GiB for the database, as much again for uploaded files |
| Standard (≈ 5 M chunks on PostgreSQL) | API: 2 processors, 2 GiB; worker: 4 processors, 8 GiB (`PRISM_RAG_WORKER_MEMORY`) | 4 processors, 16 GiB, `POSTGRES_SHARED_BUFFERS` a quarter of it | 200 GiB for the database; the object store's own |
| Scale | API pods: 0.5 processor requested, 2 GiB limit; ingestion pods: 1 processor, 6 GiB limit; background pods: 0.25 processor, 2 GiB limit | A managed or highly available PostgreSQL | By corpus |

## What the worker's memory holds

| Part | Setting | Default |
|---|---|---|
| Parser processes, each with its own limit | `Prism:Rag:ParserHost:PoolSize` × `Prism:Rag:ParserHost:MemoryLimitMegabytes` (`PRISM_RAG_PARSER_PROCESSES`, `PRISM_RAG_PARSER_MEMORY_MB`) | 2 × 2048 MiB |
| Documents parsed and indexed at once | `Prism:Rag:Jobs:Queues:ingestion:Concurrency` (`PRISM_RAG_INGESTION_CONCURRENCY`) | 1 on Compose, 2 per ingestion pod |
| The layout models, once loaded | The pack (`c-balanced` by default) | Within the parser processes' memory: a worker parsing with the default pack used 2.0 GiB in all in the platform's measurements |

Give the worker at least the parser processes' memory plus 2 GiB.

## The search store

At 1,024 dimensions a chunk took 16 to 29 KB on disk in the platform's scale run (PostgreSQL 20.6 KB with its WAL, Qdrant 16.6, Elasticsearch 22.8, OpenSearch 28.7, measured at 500,000 chunks), and its vector alone is 4 KiB, which the store must keep in memory for the tenants being searched. [Search store tuning](../operate/search-tuning.md) has the figures, the extrapolation to 100 million chunks, and each store's shards, replicas and index settings.

## Related

- [Search store tuning](../operate/search-tuning.md) and [Large-scale validation](../operate/scale-validation.md)
- [Scaling and resilience](../operate/scaling-and-resilience.md)
- [Monitoring and health](../operate/monitoring-and-health.md)
- Low-level design [L11, section 8 (capacity)](../../../design/low-level-design/L11-hosting-and-operations.md)
