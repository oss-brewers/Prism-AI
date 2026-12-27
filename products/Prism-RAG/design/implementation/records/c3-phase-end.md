# Phase C3 — End-of-phase record

**Date:** 2026-12-27 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C3.1 to C3.7, all *Done*

The checks follow the levels the owner approved on 2026-12-26: at a phase's end, the build with analysers, every unit tier, the component tier one project at a time, and a locked restore. The tiers that need the Compose deployment, the evaluation baseline or the security corpus (`test-integration`, `test-chaos`, `test-eval`, `test-security`, end-to-end) run at the milestone (deviation of C3.7).

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` with analysers, warnings as errors | Builds: 0 warnings, 0 errors (144 projects) |
| `dotnet restore --locked-mode` | The lock files hold, after a forced restore removed the entries of the deleted Models and Identity projects from 67 of them |
| `./build.ps1 openapi-check -Update` (C3.7) | The description and both clients regenerated for the routes that remain |
| Target rules | Every rule of C1 to C3 at 0; *tenant-column* at 42 tables (C7.1) |

## Tests

| Tier | Projects | Result |
|---|---|---|
| Unit, the whole solution | All | 4,279 tests, none failing. Four stale tests corrected: the plugin contract's version and ports (C3.6 made it 2.0 with eight ports removed) and the number of modules (nine) |
| Deployment | `PrismRag.Deployment.Tests` | 309 pass, 11 skipped (tools that are not installed) |
| Component | Compilation 45, Retrieval 42, Ingestion 94, Connectors 45, Memory 31, Knowledge 92, Access 3, Platform 58, Infrastructure 122, Cli 8, Client 10, Queue.Postgres 5, Layout.Onnx 7, Pdf 12, Enrichment 3 | All pass after the fixes below |
| Component and telemetry, API host | `PrismRag.Api.Tests` | 68 of 68, `AloneTests` among them |
| Component, evaluation | `PrismRag.Evaluation.Tests` | 0 of 2: the harness still wraps the platform's model resolver (gone since C2.3) and asks assistants for its answers (gone since C3.3). Open item for C5.1 and C5.2 |

What the run found and what was changed:

- The telemetry suite asked an assistant, which left with C3.3. It now retrieves with keyword analysis on the echoing model, so a request still makes a chat call through the gateway beside the question's embedding.
- The Knowledge module's route count fell to 59: the public document image went with embedding in C3.4. A catalogue test that read `/api/v1/me`, which left with Identity, takes the user from the test identities.
- A permission-sync test of Connectors expected source emails to map to users. Identity did that until C3.4. Since then the pass-through directory maps no one, as L01 specifies, and C6.3 maps through a directory the host supplies. The test host can now supply one (`ApiTestHostOptions.MapSourcePrincipals`, `TestIdentities.Directory`), and the Connectors host does.
- The grants route of a group ends with a slash in the route table, and the endpoint-metadata test now allows for it.
- The Compose files and the Kubernetes settings name the token issuer, under `PRISM_RAG_ISSUER*`: a variable whose name holds `TOKEN` counts as a credential, and a credential may have no default.

## Not run, and why

| Tier | Why | When |
|---|---|---|
| `test-integration`, `test-chaos`, end-to-end | Need the Compose deployment; the quick-start samples still ask an assistant (open item, C7.5) | The milestone |
| `test-eval` | The harness needs C5.1 and C5.2 (above) | C5.1 |
| `test-security` | The agent, conversation, pipeline and channel cases fail until they are removed (open item, C7.4); `AuditTrailTests` passed in C3.5 | The milestone |
| Release (`GeneratedClientSmokeTests`) | Need the packages that `./build.ps1 pack` and `python-client` build | C7.6 |

## Milestone *A backend*

The solution holds the nine modules of the design, references no Microsoft Agent Framework package, and runs alone with its defaults (`AloneTests`). The merge to `master` and the tiers above wait for the owner (deviation of C3.7).
