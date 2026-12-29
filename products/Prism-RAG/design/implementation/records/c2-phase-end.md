# Phase C2 — End-of-phase record

**Date:** 2026-12-27 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C2.1 to C2.3, all *Done*

The checks follow the levels the owner approved on 2026-12-26: at a phase's end, the build with analysers, the component tier of the knowledge projects one at a time, and a locked restore. Phase C2 changed every host, so the build and the unit tier covered the whole solution.

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` with analysers, warnings as errors | Builds: 0 warnings, 0 errors |
| `dotnet restore --locked-mode` | The lock files hold |
| `./build.ps1 notices` | Regenerated for Prism Gateway's packages |
| `./build.ps1 scan` | No known vulnerability; the shipped npm packages' licences pass; no secret in `products/Prism-RAG`. The target fails because its secret scan reads every tracked file of the monorepo from its root and reports test fixtures of Prism-Agents, Prism Gateway and Prism AI Studio: its scope is narrowed to the product with C7.3's gates (open item) |
| `./build.ps1 openapi-check -Update` | The description and both clients regenerated without the Models module's routes |

## Tests

| Tier | Projects | Result |
|---|---|---|
| Unit, the whole solution | All | 6,336 tests: 6,322 pass, 11 skipped, 3 fail (the known Agent Framework 1.29 tests of `PrismRag.AI`, in code that leaves in C3.6); one more, a test of the test plugin's settings, was corrected |
| Component, knowledge side | Knowledge 93, Retrieval 42, Ingestion 114, Memory 31, Compilation 45, Connectors 45, Platform 174, Identity 247, Client 13, Cli 8, Infrastructure 122 | All pass after the fixes below, apart from one Identity test that timed out under load and passes alone |
| Component and telemetry, API host | Api 95 component, 11 telemetry | All pass after the fixes below |

Every test host now reaches its models through an in-memory Prism Gateway whose connections the scripted providers serve. What the run found and what was changed:

- The Models module had registered the token counters and the model directory; the model path registers the counters, and the OpenAI-compatible model list no longer lists models.
- The gateway's PostgreSQL store takes the host's connection string, and a host without a database keeps the gateway's stores in memory.
- Model telemetry is Prism Gateway's: the hosts subscribe to its source and meter, and the catalogue, dashboards and alerts read its metrics.
- Gateway codes for an unknown model, connection or route answer 404 (`model_not_found` on the OpenAI-compatible routes).
- Tests that named provider instances, the playground and Prism-RAG's own model metering now use the gateway's connections, an assistant on the echoing connection and the gateway's usage records.

## The exit criterion

*The fifth list of `TargetRules` is empty:* `no-provider-client` lists no project. *The experience modules obtain their models through the same resolver:* Conversations, Agents, the nodes plugin and the API's OpenAI-compatible routes call `IModelResolver`, which is `GatewayModelResolver` in every host.

## Left for later

The security suites' tests of provider-instance secrets and routes, and the end-to-end, UI, load and migration tests that still create provider instances, run at the milestone and are reworked there (open item). The guides under `Prism-RAG/docs` still describe provider instances; C7.5 rewrites them.
