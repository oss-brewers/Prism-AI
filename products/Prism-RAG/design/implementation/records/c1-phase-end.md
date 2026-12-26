# Phase C1 — End-of-phase record

**Date:** 2026-12-26 · **Branch:** `prism-studio/implementation` (deviation of 2026-12-26) · **Packages:** C1.1 to C1.8, all *Done*

The owner asked for the suites to run at the end of each phase rather than after every package (deviation of 2026-12-26). This record holds that run for phase C1.

## Build

| Step | Result |
|---|---|
| `dotnet build PrismRag.slnx` (warnings as errors through the props) | Builds: 0 warnings, 0 errors |
| `dotnet format whitespace --verify-no-changes`, the projects C1.4 and C1.5 changed | Clean after the formatter's fixes |

## Tests

| Tier | Total | Passed | Failed | Skipped | Notes |
|---|---|---|---|---|---|
| Unit, the whole solution | 6,707 | 6,691 | 5 | 11 | Two failures were C1.4's and are fixed: the options reference page (three new keys, regenerated) and the schema-version pin (the migration `StageKeys` raises the relational schema to 1.19). Three are `PrismRag.AI.Tests` on Agent Framework 1.29, in code that leaves in C3.6 (open item) |
| Component, project by project (77 projects) | 1,466 | 1,460 | 6 | 0 | All six fixed but two: see below. Run one project at a time; all at once overloads Docker (container-name clashes, timeouts) |
| Ingestion component, both engines | 107 | 107 | 0 | 0 | After the fixes below; four API-host tests answered `503 database.unavailable` under the load of the whole project's run and pass alone |
| Parity | 20 | 20 | 0 | 0 | Class (c) also through `IAnswerService` (19 knowledge turns) |

Of the six component failures:

- **Two were regressions of the move to .NET 11 (C0.6)**, in queries over array columns: the document access filter (`PermissionSyncTests` in Connectors) and the agents' tag filter. EF Core 11 translates no array operator over a column configured with `Property(...)`; the five such columns (the access list of documents; the agents' tags, attachments, skill resources and scripts) are now configured with `PrimitiveCollection(...)`, as the model snapshots already recorded them, and an array's `Contains` inside a query is called as `Enumerable.Contains` (C# 14 binds it to the span overload otherwise). Probed with `ToQueryString` before the change.
- **Two were the API's description**: the committed OpenAPI document is now written as 3.2.0 by .NET 11 and was regenerated, and a test still named the error code of the declarative adapter deleted in C0.6.
- **Two remain, in code that leaves**: the Prism AI Workflow host plugin's role-gate tests find a `ModelNodeStartupCheck` service that Prism AI Workflow's source added (C3.6 deletes the plugin); recorded as an open item.

The first component run of the phase found two leftovers of C1.2 in the ingestion tests (the harness did not register `IModelResolver`; two tests named the enrichment feature by its old prefix), corrected and logged in the deviations.

## The exit criterion

*The first four lists of `TargetRules` are empty.* Two are, two are not:

| List | Left | Why, and where it ends |
|---|---|---|
| `no-ai-reference` | `PrismRag.Ingestion` | The pipeline nodes and the canvas of custom pipelines. The stage runner runs the built-in pipelines without them (no type of `PrismRag.AI` on the stack, asserted by `ResumeTests`); the reference goes when the canvas leaves in C3.2, the order the plan's README already records (the stage runner before the canvas) |
| `no-agent-abstractions` | — | Empty |
| `no-leaving-contracts` | 4 files | `SourcePrincipals` in three files of Knowledge and in Retrieval's access steps (C6.3) and `EmbedGrant` in the knowledge endpoints (C3.4), as the deviation of C1.1 records |
| `infrastructure-alone` | — | Empty |

*`test-parity` passes on the new code paths:* class (c) through the answer service; class (a) still reproduces the parser and chunker bodies (deviation of C1.4). *No module has moved:* none has.
