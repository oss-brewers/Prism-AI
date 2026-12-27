# Phase C5 — End-of-phase record

**Date:** 2026-12-27 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C5.1 to C5.10, all *Done*

The checks follow the levels the owner approved on 2026-12-26, with two changes the owner asked for on 2026-12-27: the design documents and the deviation rows are written once at the phase's end, and items secondary to a package are deferred as open items. The component tiers ran in three parallel lanes, one project at a time in each.

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` with analysers, warnings as errors | Builds: 0 warnings, 0 errors, after the fixes below |
| `dotnet restore --locked-mode` | The lock files hold |
| `./build.ps1 openapi-check -Update` | The description and both clients regenerated with the routes of C5: answers and citation attribution, the graph's entities, neighbours and communities, the tool routes, evaluation runs by strategy, the profile catalogue and applying a profile; the client and the CLI build against them |
| Design links and names | Every relative link resolves; none of the reference implementation's names appears |

## Tests

| Tier | Projects | Result |
|---|---|---|
| Unit, the whole solution | All | 5,085 tests; one failed, fixed (below) and run again: the architecture tests 569 of 569 |
| Component | Access 3, Api 66, Cli 10, Client 10, Compilation 45, Connectors 45, Infrastructure 122, Ingestion 98, Knowledge 92, Memory 31, Platform 88, Enrichment 3, Layout.Onnx 7, Pdf 12, Queue.Postgres 5, Retrieval 50, Templates 30 | All pass after the fixes below |
| Component, evaluation | `PrismRag.Evaluation.Tests` | 38 of 38, the MVP suite on Qdrant within its baseline's tolerance: the harness, failing since C3, works again (C5.9) |
| Conformance | `TCK-STRATEGY` on `hybrid`, `corrective`, `graph` and `sql`; the kits of C4 | Pass |

What the run found and what was changed:

- **The analysers** found PublicAPI entries missing for the contracts of C5.9 and C5.10, `DateTimeOffset.UtcNow` in the strategy kit and two test files (now `TimeProvider`), a public `List` in the scripted agentic retriever, a serializer's options made per call, a case comparison without a comparison kind, and unused usings.
- **The architecture tests** found the answer measures tokenising text with a regular expression; they now use the deployment's analyser, and runs of letters and digits only where none is registered.
- **An evaluation run under a template** raised `topN` to the metrics' depth, which a template refuses as widening it. Under a template the page is now the template's.
- **The route lists**: the Retrieval module's routes are 24 (the tool routes of C5.7), the Compilation module's 22 (the communities of C5.6).
- Two tests of C5.9 and C5.10 expected the old summary line of the harness, and a template reference without its version.

## Milestone *Four forms of RAG*

The strategies `hybrid`, `corrective`, `graph` (local, global, mixed), `agentic` (through a host's retriever), `sql` and the wiki's records are in place, with evaluation by strategy and per-strategy baselines. The milestone's record (one set, each strategy, quality and cost side by side) needs runs with real models: the harness records and replays them (`run --strategy <name> --mode record`), and the record is made at the milestone (open items).

## Not run, and why

| Tier | Why | When |
|---|---|---|
| `test-integration`, `test-chaos`, end-to-end | They need the Compose deployment | The milestone |
| The strategy records under real models; parity class (d) | They need a live provider; the parity recording is re-derived for the toolset | The milestone (deferred by the owner, 2026-12-27) |
| `test-security` | The cases of removed features fail until C7.4 removes them | The milestone |

## Deferred by the owner on 2026-12-27

- The CLI commands `prismrag eval run`, `compare`, `baseline` (C5.9): to C7.
- The template test's stored-document and blob samples (C5.1, C5.10): to C7.
- Tagging the routes a designer uses in the published description (C5.10): to C7.

## Decisions waiting for the owner

- The import tool `tools/PrismRag.Migration`: keep it, or retire it with the platform's export format.
- Merging milestones *A backend* and *Templated* (and now the strategies of *Four forms of RAG*) to `master`: the work stays on `prism-studio/implementation`, unpushed.
- A dataset's default retrieval template: applying a profile returns the retrieval template for requests to name, as a dataset has none yet.
- The parsing mode stays a dataset's default until C6.6 removes it (deviation of C4.4); template groups become compilation templates in C7.1 (deviation of C4.8).
