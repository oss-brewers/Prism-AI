# Phase C4 — End-of-phase record

**Date:** 2026-12-27 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C4.1 to C4.10, all *Done*

The checks follow the levels the owner approved on 2026-12-26: at a phase's end, the build with analysers, every unit tier, the component tier one project at a time, and a locked restore. The tiers that need the Compose deployment, the evaluation baseline or the security corpus run at the milestone.

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` with analysers, warnings as errors | Builds: 0 warnings, 0 errors, after the fixes below |
| `dotnet restore --locked-mode` | The lock files hold |
| `./build.ps1 openapi-check -Update` | The description and both clients regenerated with the routes of C4: templates and their versions, validation, testing, export and import, skills, the catalogue (chunkers, enrichers, compilers, templates, functions, ontologies, capabilities, parsing modes), a dataset's templates and reapplying |

## Tests

| Tier | Projects | Result |
|---|---|---|
| Unit, the whole solution | All | 4,985 tests, none failing (11 skipped); the web client's 23 tests pass |
| Component | Access 3, Api 62, Cli 10, Client 10, Compilation 45, Connectors 45, Infrastructure 122, Ingestion 98, Knowledge 92, Memory 31, Platform 88, Enrichment 3, Layout.Onnx 7, Pdf 12, Queue.Postgres 5, Retrieval 42, Templates 24 | All pass after the fix below |
| Component, evaluation | `PrismRag.Evaluation.Tests` | 0 of 2, as at the end of C3: the harness still needs C5.1 and C5.2 (open item) |
| Conformance | `TCK-FUNCTION` on the built-in functions, `TCK-TEMPLATE` on the built-in ingestion templates, `TCK-COMPILER` on the compilers | Pass |

What the run found and what was changed:

- **A tenant's erasure and its completeness check** removed and counted rows by `workspace_id` in every table under the isolation policy. The tables of C4 (templates, their versions, skills, dataset template pins) hold the tenant in `tenant_id`, so the check failed on them. The table query now gives each table's tenant column, and the eraser and the check use it.
- **The skill upload route** described its zip body with the form's schema, a list of files, and the regenerated .NET client did not compile. Both content types are now described as bytes; the route still takes both.
- **The analysers** found, in code written during the phase: string searches without a comparison (now span searches), lower-casing for wire values (now the camel-case naming policy, which gives the same words), two `TryParse` results left unchecked, an archive that could fail to open outside the guard, and `JsonDocument` parses that leaked. Two suppressions were added to `.editorconfig`, each with its reason: CA2012 for NSubstitute's configuration of members that return a `ValueTask`, and CA5394 for `TCK-FUNCTION`'s seeded generator.
- **The parity tests' plugin catalogue** did not implement the function port that C4.5 added to `IPluginBuilder`.

Earlier in the phase, building the milestone test found two defects of the extract stage (C4.7): its cache key exceeded the key column, and the cache's insert sent untyped nulls. Both are fixed (C4.9).

## Milestone *Templated*

`CliTemplateTests` holds the milestone's journey: a skill and two templates written as files are pushed, validated, tested on a sample and published from the command line; a dataset takes the ingestion template, and an upload ingests with the extraction it names. Finding the extracted metadata through a retrieval filter waits for C5.1's retrieval service (open item).

## Not run, and why

| Tier | Why | When |
|---|---|---|
| `test-integration`, `test-chaos`, end-to-end | They need the Compose deployment, and the integration failures recorded during C4 (open item) | The milestone |
| `test-eval` | The harness needs C5.1 and C5.2 | C5.1 |
| `test-security` | The cases of removed features fail until C7.4 removes them | The milestone |

## Decisions waiting for the owner

- The import tool `tools/PrismRag.Migration`: keep it, or retire it with the platform's export format.
- Merging milestone *A backend* (and now *Templated*) to `master`: the work stays on `prism-studio/implementation`, unpushed.
- The parsing mode stays a dataset's default until C6.6 removes it (deviation of C4.4).
- Template groups become compilation templates in C7.1's baseline rather than through a migration now (deviation of C4.8).
