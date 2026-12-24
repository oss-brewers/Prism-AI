# WP-0.2 — Each gate seen to fail on a deliberate violation

**Date:** 2026-12-23 · **Where:** a Windows 11 workstation, .NET SDK 11.0.100, PowerShell 7, from `products/Prism-Agents/` · **Linked from:** [STATUS.md](../STATUS.md), section 3

GitHub Actions could not run on the account on this date (billing), so the pipeline of [`.github/workflows/prism-agents.yml`](../../../../.github/workflows/prism-agents.yml) has not run. Every step it calls is a `build.ps1` target, and each target was run locally: first on the clean tree, where each passed, then once with a deliberate violation, where each failed with the exit code and message below. A script made each violation, ran the target and restored the tree; the tree was checked afterwards (`git status`, the restored files).

| Gate (`./build.ps1 …`) | Violation | Exit | What the gate reported |
|---|---|---|---|
| `format` | A source file of the core indented with tabs, a block-scoped namespace, Windows line ends | 1 | `FormatViolation.cs(7,2): error ENDOFLINE: Fix end of line marker` (and the whitespace errors); `format failed with exit code 2` |
| `build` | An unused local variable in the core (CS0219), with warnings as errors | 1 | `1 Error(s)`; `build failed with exit code 1` |
| `architecture` | The core reflects over a non-public field (`BindingFlags.NonPublic`), design 01 §3 rule 7 | 1 | `FrameworkInternalsRuleTests` failed: `Tests failed in: Prism.Agents.ArchitectureTests` |
| `api-baseline` | A public type in `Prism.Agents.Abstractions` with no line in `PublicAPI.Unshipped.txt` (EXT-5) | 1 | `error RS0016: Symbol 'Prism.Agents.ApiViolation' is not part of the declared public API`; `The public API differs from the baseline in: Prism.Agents.Abstractions` |
| `licences` | `MIT` removed from `build/licences.allow.json`, so every MIT package is outside the list (NFR-LIC-2) | 1 | Every MIT package named with its version, such as `System.Diagnostics.EventLog 6.0.0: MIT`; `licences failed with exit code 1` |
| `coverage-gate` | 40 methods added to the core that no test calls | 1 | `Coverage gate failed: Prism.Agents: 53.2% of lines covered, below the threshold of 90%` |
| `coverage-gate -Project Prism.Agents.Abstractions.Tests` | Coverage taken from one test project, so two projects have no report | 1 | `Prism.Agents: no coverage was recorded`, `Prism.Agents.Testing: no coverage was recorded` |
| `status` | The row of WP-0.8 removed from STATUS.md | 1 | `Status check failed: WP-0.8 has no row with a status in STATUS.md` |
| `docs` | A Markdown file with a link to a file that does not exist (NFR-MNT-2) | 1 | `DocsViolation.md:1: the link 'docs/no-such-guide.md' points at nothing` |
| `probe` | One statement of the recorded summary of Agent Framework 1.29.0 flipped, as a changed behaviour shows | 1 | `FrameworkProbeTests.The_summary_matches_the_record_of_the_pinned_version` failed, listing the statement that changed |
| `vulnerability` (and `restore`) | A test project pinned to `System.Text.Json` 8.0.0, which has high-severity advisories (NFR-SEC-3) | 1 | Restore stops first: `error NU1903: Package 'System.Text.Json' 8.0.0 has a known high severity vulnerability, GHSA-8g4q-xg66-9fp4` (NuGet's audit, warnings as errors); `vulnerability` then reports `dotnet list package --vulnerable failed` |
| `mutation` | The tests of the error mapping removed, so its mutants survive | 1 | `Mutation gate failed: error mapping 0.0% (at least 70% each)`, with the surviving mutants listed |
| `gate-tests` | The coverage gate changed to hold the core to 85% of lines, which its own test pins at 90% | 1 | `Passed: 20 Failed: 2`; `2 gate test(s) failed` |

Each architecture rule is also shown to fail by `RuleSelfTests` (tests/Prism.Agents.ArchitectureTests), which applies every rule to a violation made for it on every build, so the proof does not rest on this one run.

**Runs on the clean tree, the same day:** `restore`, `build`, `format`, `api-baseline`, `architecture`, `licences` (70 packages, all allowed), `probe`, `test-unit`, `test-component`, `test-conformance` (no conformance test exists yet: WP-1.3), `coverage-gate`, `status`, `docs`, `gate-tests`, `vulnerability` (none found), `mutation` (81.6%: error mapping 100%, identifiers 79.6%) and `verify` passed. `test-integration`, `test-security`, `test-durability`, `test-samples` and `bench` stop with "not yet available" and the work package that brings them, as WP-0.1 asks; the pipeline does not call them.

**Not yet seen:** a pull request on which the pipeline rejects each violation (exit criterion 1 of phase 0). It needs GitHub Actions, and is the condition that keeps WP-0.2 in review.
