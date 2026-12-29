# Phase C6 — End-of-phase record

**Date:** 2026-12-28 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C6.1 to C6.6, all *Done*; the component tiers did not run (below)

The checks follow the levels the owner approved on 2026-12-26 and the changes of 2026-12-27: the design documents and deviation rows are written once at the phase's end, secondary items are deferred as open items, and independent packages ran as up to three agents in their own worktrees (C6.2 and C6.5), whose commits were brought onto the branch and whose worktrees and branches were then removed.

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` with analysers, warnings as errors | Builds: 0 warnings, 0 errors, after the fixes below |
| `dotnet restore --locked-mode` | The lock files hold, the new `PrismRag.Server` project's included |
| `./build.ps1 openapi-check -Update` | The description re-recorded under `/rag/v1` (188 paths), with `retryable` in the problem schema; the .NET client (now `Generated.Rag.V1`) and the TypeScript client regenerated; the CLI, the import tool and the tests build against them |
| `./build.ps1 web-lint`, `web-test`, `web-client-check` | Pass: 24 tests; the TypeScript client's helpers and tests refreshed (answers in place of assistants and agents) |
| Design links and names | Every relative link resolves; none of the reference implementation's names appears |

## Tests

| Tier | Projects | Result |
|---|---|---|
| Unit, the whole solution | All | 10,222 passed, 24 skipped; the failures it found (the CLI's, the import tool's and the options page's tests after the routes moved to `/rag/v1`) were fixed and their projects run again: Cli 135, Migration 63, Deployment 320 |
| Architecture | `PrismRag.ArchitectureTests` | 576 of 576 |
| Conformance, in process | `TCK-SEARCH` on the seven in-process providers | Pass, the new case of string principals included |
| Component, Docker | Every project of the component tier | **Not run.** Docker Desktop stopped answering during the phase (the system drive kept filling) and did not come back; the tests of C6.2 to C6.6 that need PostgreSQL are written and build, and have not run |

Before Docker stopped, the component tiers ran green for C6.1 (all lanes but the API description, re-recorded here), and the conformance kits passed (481 and 324).

What the checks found and what was changed:

- **The analysers** found the PublicAPI entries of the new contracts (Memory's forgetting, Platform's limits and lifecycle, Knowledge's access update, the server package) missing, case folding of domains (suppressed with a reason in `.editorconfig`), and unused usings.
- **The architecture tests** found the erasure job holding the system scope; it now crosses into the tenant through `TenantCrossing`. The solution inventory gains `PrismRag.Server`.
- **The problem texts** lacked the title of `ErrorKind.Gone` (C6.5) in the five languages, and the status test its row.
- **In-process callers** that open only `KnowledgeScope` had no role; the tenant context now gives them the role their permissions map to.

## Not run, and why

| Tier | Why | When |
|---|---|---|
| Component (all lanes), `test-security`, the migrator's tests against PostgreSQL | Docker does not answer on this machine | As soon as Docker answers; before the milestone |
| `./build.ps1 python-client` | Needs Docker | With the component tiers |
| `test-integration`, `test-chaos`, end-to-end | They need the Compose deployment | The milestone |

## Deferred, with the reason

- Datasets' parsing mode to template pins, and `ParsingMode` leaving the contracts (C4.4 to C6.6): to C7.1, with the one baseline. The conversion builds tenant templates from each dataset's settings, which a SQL migration cannot do.
- The suite's shared cross-cutting codes (AR-5): not adopted; L10 section 7 keeps `access.*`. A decision for the owner and the suite.
- Packaging `PrismAI.RAG.Server`: the modules and the infrastructure have no packages of their own yet (C7.3, C7.5).
- The database role's rename to `prism_rag_app`, the gateway-role test of `SchemaGuardTests`, forgetting a user as an operation above 10,000 rows: to C7.
- `ClientContractTests` for the TypeScript and Python clients against a host: the TypeScript client's own tests call it through a stub; the Python client is built by `python-client`.

## Decisions waiting for the owner

- The import tool `tools/PrismRag.Migration` (now on `/rag/v1`): keep it or retire it; C6.5 has no import route.
- AR-5, the shared error codes (above).
- Merging the milestones to `master`: the work stays on `prism-studio/implementation`, unpushed.
- A dataset's default retrieval template.
- The two leftover agent worktree folders under `C:\Work\Prism-Suite\.claude\worktrees` that hold paths too long to delete without the owner's leave.
