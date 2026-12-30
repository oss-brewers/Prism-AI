# Phase C7 checkpoint (2026-12-28)

Phase C7 is not finished: C7.4 needs the database and container tiers, and C7.6 needs the owner (the merge to `master`, the tag, the release). This record holds what was built and checked so far.

## Work packages

| WP | State | Commits |
|---|---|---|
| C7.1 One baseline | Done | ed7edac3, 27e6fe6c, 334c2354, 3478f152 |
| C7.2 The index schema on every provider | Done | 273f05ea |
| C7.3 Deployment assets and images | Done | 750e218a |
| C7.4 The requirement suites | In progress: the request-limit surfaces fixed | ab1304eb |
| C7.5 Documents | Done | c1aa126c |
| C7.6 Release 1.0 | Not started | — |

Phase checks and the design as built: 0b00bdbe, and the commit of this record.

## Checks run

| Check | Result |
|---|---|
| `dotnet build PrismRag.slnx -warnaserror` (analysers, PublicAPI baselines) | Clean |
| `./build.ps1 openapi-check -Update` | `openapi/v1.json` re-recorded, the .NET and TypeScript clients regenerated |
| `./build.ps1 test-unit` | Passed, 0 failed; web tests 24 of 24 |
| `./build.ps1 web-lint`, `web-client-check` | OK |
| `dotnet restore --locked-mode` | OK, no lock file changed |
| Architecture tests | 576 of 576 |
| `docs-build`, `api-reference -Check` | OK (C7.5) |
| `python tools/prism-rag-plan.py --check` | Consistent |
| Every module's model against its baseline (`*ModelTests`) | Equal |

## Not run

| What | Why | When |
|---|---|---|
| Component, integration and E2E tiers, `test-security`, the migrator's database tests (`PreBaselineDatabaseTests`), `TCK-SEARCH` on the container stores, `MinimalProfileTests`, the quick-start sample tests | Docker Desktop does not answer on this machine | As soon as it answers; they are C7.4's |
| The schema `prism_rag` | Needs the database tiers to check the search path of every connection | With them |
| C7.6 | The owner's decisions | When the owner says |

## Since this record (2026-12-30)

C7.4 ran with Docker on 2026-12-28 and is done. C7.6 prepared the release: the notices, the scan, the release scripts, the versions at 1.0.0, the merge to `master` and the suite-wide tag `v1.0.0` (caf33ea8). Nothing is released: the owner stated on 2026-12-30 that the version and the tag name the version being prepared, and the release itself, publishing the packages and the images, waits on the owner. [STATUS](../STATUS.md) holds the rows, the deviation of 2026-12-30 and the open items.
