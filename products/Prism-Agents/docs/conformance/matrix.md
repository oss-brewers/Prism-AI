# The conformance and platform matrix

**Work package:** WP-9.2 · **Design:** [13, section 6](../../../../design/Prism-Agents/design/13-test-strategy-and-quality-gates.md) · **Plan:** [phase 9](../../../../design/Prism-Agents/implementation/10-phase-9-release.md) · **Requirements:** EXT-7, MDL-10, NFR-PRT-1, PLT-5

This page lists every cell of the matrix that the release must pass: each conformance kit on each implementation that ships, on each platform, PostgreSQL version, sandbox runtime and framework version. For each cell it names the test classes, the pipeline job that runs it (`.github/workflows/prism-agents.yml`), and its last result with its date. A result is written here from a run, never from expectation: a cell that has not run says so.

Every cell is the same test classes run with a different environment, so a developer runs a cell with the command the pipeline runs:

| Dimension | How a run selects it | Command |
|---|---|---|
| PostgreSQL version | `PRISM_AGENTS_POSTGRES_IMAGE` (`postgres:17-alpine` when unset) | `build.ps1 test-conformance -Integration`, `test-integration`, `test-security`, `test-durability -Integration` |
| Sandbox runtime | `PRISM_AGENTS_SANDBOX_RUNTIME` (`runsc` for gVisor; the engine's default when unset); the executor's fixtures read `Prism__Agents__Sandbox__Container__Runtime` | `build.ps1 test-conformance -Integration`, `test-integration`, `test-security`, each with `-Projects` naming the sandbox projects |
| Sandbox engine | `PRISM_AGENTS_SANDBOX_ENGINE` (Podman's socket; the machine's Docker when unset), with `DOCKER_HOST` and `Prism__Agents__Sandbox__Container__Endpoint` set to the same socket | as above |
| Agent Framework version | `-p:FrameworkVersion=<version>` (1.29.0, the lowest supported, by default) | `dotnet build Prism.Agents.slnx -p:FrameworkVersion=<version>`, then `build.ps1 probe` |
| Operating system | the runner | `build.ps1 test-unit`, `test-component`, `test-conformance` |

A fixture that cannot start its dependency fails; it does not skip (design 13, section 6). The skips in the results below are the kits' own: a case that needs a capability the implementation does not declare.

## Suite cells

The local results are from Windows 11 (x64) with Docker Desktop 29.5.3 (Linux virtual machine, kernel 5.15, WSL 2) and .NET SDK 11.0.100, run one project at a time.

| Suite | Implementation | Test classes | Pipeline job | Last result |
|---|---|---|---|---|
| `TCK-STORE` | In memory | `InMemoryRunStoreConformance`, `InMemoryStepJournalConformance`, `InMemorySessionStoreConformance`, `InMemoryTenantStoreConformance`, `InMemoryTenantDataStoreConformance`, `InMemoryAuditStoreConformance`, `InMemoryFileStoreConformance`, `InMemoryContextItemStoreConformance` (`Prism.Agents.Conformance.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 69 of 69 pass |
| `TCK-STORE` | PostgreSQL, plain and with content protection | `PostgreSql*Conformance` and `EncryptedPostgreSql*Conformance` (`Prism.Agents.IntegrationTests`) | `integration` (15, 16, 17, 18) | See [PostgreSQL cells](#postgresql-cells) |
| `TCK-TENANCY` | In memory | `InMemoryStoreTenancyConformance` | `pull-request`, `platforms` | 2026-12-24, Windows: 7 of 7 pass |
| `TCK-TENANCY` | `prism_agents` on PostgreSQL | `PostgreSqlTenancyConformance`, `PostgreSqlStoreTenancyConformance` | `integration` | See [PostgreSQL cells](#postgresql-cells) |
| `TCK-TENANCY` | `prism_workflow` on PostgreSQL | `PrismWorkflowTenancyConformance` | `integration` | See [PostgreSQL cells](#postgresql-cells) |
| `TCK-RUNHOST` | The in-process host | `InProcessRunHostConformance` | `pull-request`, `platforms` | 2026-12-24, Windows: 19 pass, 2 skipped (the durable cases; the host declares no durability) |
| `TCK-RUNHOST` | The Prism AI Workflow host, in memory | `PrismWorkflowRunHostConformance` (`Prism.Agents.PrismWorkflow.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 21 of 21 pass |
| `TCK-RUNHOST` | The Prism AI Workflow host on PostgreSQL, two processes | `PostgreSqlRunHostConformance` (`Prism.Agents.DurabilityTests`) | `integration` | See [PostgreSQL cells](#postgresql-cells) |
| `TCK-TOOL` | Host functions | `HostFunctionToolConformance` | `pull-request`, `platforms` | 2026-12-24, Windows: 6 of 6 pass |
| `TCK-TOOL` | MCP | `McpToolConformance` (`Prism.Agents.Mcp.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 6 of 6 pass |
| `TCK-TOOL` | Built-in tools | `BuiltInToolConformance` (`Prism.Agents.Tools.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 6 of 6 pass |
| `TCK-GUARD` | The outbound guard | `OutboundGuardConformance` (`Prism.Agents.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 58 of 58 pass |
| `TCK-SANDBOX` | The testing package's fake, with sessions and without | `FakeSandboxConformance`, `StatelessFakeSandboxConformance` | `pull-request`, `platforms` | 2026-12-24, Windows: 40 pass, 4 skipped (session cases where no session is declared, and the reverse) |
| `TCK-SANDBOX` | The remote provider against the executor over the fake | `RemoteSandboxConformance` (`Prism.Agents.Sandbox.Remote.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 21 pass, 1 skipped (`Sessions`) |
| `TCK-SANDBOX` | The container provider; the remote provider against the executor over it | See [sandbox cells](#sandbox-cells) | `sandbox-runtimes`, `integration`, `sandbox-desktop` | See [sandbox cells](#sandbox-cells) |
| `TCK-EXECUTOR` | The executor over the fake provider | `ExecutorConformance` (`Prism.Agents.Sandbox.Executor.Tests`) | `pull-request`, `platforms` | 2026-12-24, Windows: 18 of 18 pass |
| `TCK-EXECUTOR` | The executor over the container provider | `ContainerExecutorConformance` | `sandbox-runtimes`, `integration` | See [sandbox cells](#sandbox-cells) |
| The kits' self-tests | Broken implementations | `ConformanceKitSelfTests`, `SandboxKitSelfTests`, `SandboxEscapeKitSelfTests` | `pull-request`, `platforms` | 2026-12-24, Windows: 18 of 18 pass (each kit catches its broken implementations) |
| `TCK-MODEL` | Anthropic, OpenAI, an OpenAI-compatible endpoint, Ollama | Prism Gateway's `TCK-MODEL-CHAT` | Not in this pipeline: Prism Gateway's, against the pinned gateway version, whose recorded results are the evidence (MDL-10) | Not run here |

## PostgreSQL cells

Each cell is one PostgreSQL server in a container of the image `postgres:<version>-alpine`, chosen by `PRISM_AGENTS_POSTGRES_IMAGE`; the image a run started was read from the engine's events. The `TCK-STORE` column counts both store fixtures (plain, 69 cases; with content protection, 53); the Prism AI Workflow store contract is that package's own store suite on the same server.

| PostgreSQL | `TCK-STORE` | `TCK-TENANCY` `prism_agents` | `TCK-TENANCY` `prism_workflow` | Prism AI Workflow store contract | `TCK-RUNHOST`, Prism AI Workflow host | Date | Result |
|---|---|---|---|---|---|---|---|
| 15 | 122 pass | 13 pass | 6 pass | 170 pass | 21 pass | 2026-12-24 | passed: 332 of 332 |
| 16 | 122 pass | 13 pass | 6 pass | 170 pass | 21 pass | 2026-12-24 | passed: 332 of 332 |
| 17 | 122 pass | 13 pass | 6 pass | 170 pass | 21 pass | 2026-12-24 | passed: 332 of 332 |
| 18 | 122 pass | 13 pass | 6 pass | 170 pass | 21 pass | 2026-12-24 | passed: 332 of 332 |

These are the cells' conformance kits (`Prism.Agents.IntegrationTests` with the trait `Conformance`, 311 cases, about 20 seconds; and `PostgreSqlRunHostConformance`, 21 cases, about 30 seconds). The pipeline's `integration` job also runs the integration and security tiers and the samples' real modes in each cell; on this machine they ran on PostgreSQL 17 only (the samples' real modes: 2 of 2 pass on 2026-12-24).

## Sandbox cells

`SandboxPlatformMatrixTests` reads this table: a cell that passed must run a runtime that `SandboxPlatformDescriptor` supports on its platform, a cell whose engine refused the runtime must be one the descriptor refuses, and every level the descriptor gives on Linux must have a row. The isolation each level gives, from these results, is in [sandbox isolation levels](../security/sandbox-isolation-levels.md).

| Cell | Provider | Platform | Engine | Runtime | Result | Date |
|---|---|---|---|---|---|---|
| 1 | Container | windows | Docker Desktop 29.5.3 (its Linux virtual machine) | default | passed: `TCK-SANDBOX` 27 pass and 1 skipped (`Sessions`), the escape set 26 of 26, `SandboxPlatformDescriptorTests` 13 of 13 | 2026-12-24 |
| 1x | The executor over the container provider | windows | Docker Desktop 29.5.3 | default | passed: `TCK-EXECUTOR` (`ContainerExecutorConformance`) 18 of 18 | 2026-12-24 |
| 4 | Remote, against the executor over the container provider | windows | Docker Desktop 29.5.3, through the executor | default | passed: `TCK-SANDBOX` 21 pass and 1 skipped (`Sessions`), the escape set 26 of 26 | 2026-12-24 |
| 2w | Container | windows | Docker Desktop 29.5.3 | runsc | refused: the engine offers `io.containerd.runc.v2`, `nvidia` and `runc` only (`docker info`), and the provider refuses `runsc` there with the reason | 2026-12-24 |
| D | Container and remote | osx | Docker Desktop on macOS | default | pipeline only, not yet run (`sandbox-desktop`, off until a self-hosted runner is registered) | — |
| L1 | Container, executor and remote | linux | Docker on the runner (x64) | default | pipeline only, not yet run (`sandbox-runtimes`, cell `default`; also inside each `integration` cell) | — |
| 2 | Container, executor and remote | linux | Docker on the runner (x64) | runsc | pipeline only, not yet run (`sandbox-runtimes`, cell `gvisor`) | — |
| 3 | Container, executor and remote | linux | Podman's Docker-compatible API on the runner | default | pipeline only, not yet run (`sandbox-runtimes`, cell `podman`) | — |
| K | Container | linux | Docker with Kata Containers | kata-runtime | not in the pipeline: hosted runners give no nested virtualisation; needs a self-hosted runner with KVM | — |

## Platform cells

| Platform | Runner | Tiers | Pipeline job | Last result |
|---|---|---|---|---|
| Windows x64 | `windows-latest` | unit, component, conformance in memory | `platforms` | 2026-12-24, this machine: conformance and unit green; component 2 failures in code another session was changing, to be run again (the [local run](#the-local-run-of-2026-12-24)) |
| Linux x64 | `ubuntu-latest` | unit, component, conformance in memory; every container and PostgreSQL cell | `platforms`, `pull-request`, `integration`, `sandbox-runtimes`, `durability` | pipeline only, not yet run |
| Linux arm64 | `ubuntu-24.04-arm` | unit, component, conformance in memory | `platforms` | pipeline only, not yet run |
| macOS (arm64) | `macos-latest` | unit, component, conformance in memory | `platforms` | pipeline only, not yet run |

.NET is not a dimension: every package targets .NET 11, which `BuildSmokeTests` checks (NFR-MNT-3, the owner's decision of 2026-12-23).

## Framework version cells

| Agent Framework | Pipeline job | Last result |
|---|---|---|
| 1.29.0, the lowest supported and the pinned version | `framework` (`lowest`); every other job builds against it | 2026-12-24, Windows: every suite cell above ran against it |
| The newest stable release on nuget.org, looked up at run time | `framework` (`newest`), with `PRISM_PROBE_ALLOW_UNRECORDED=1` until its probe summary is reviewed | pipeline only, not yet run |

## The local run of 2026-12-24

Run on the machine above, one container-using project at a time, by WP-9.2:

| Run | Command | Result |
|---|---|---|
| Conformance in memory, every project | `build.ps1 test-conformance` | 292 pass, 7 skipped (capabilities not declared), 0 failed |
| PostgreSQL 15, 16, 17, 18 | `Prism.Agents.IntegrationTests` with `--filter-trait Category=Conformance`, then `Prism.Agents.DurabilityTests` with `--filter-class …PostgreSqlRunHostConformance`, each version in turn | 332 of 332 in each |
| Sandbox, Docker Desktop's default runtime | the classes of cells 1, 1x and 4 | 131 pass, 2 skipped (`Sessions`) |
| Samples | `build.ps1 test-samples -Integration` | 22 of 22 (Samples tier), 2 of 2 (Integration tier) |
| A2A preview | `dotnet build Prism.Agents.Protocols.A2A.slnf -warnaserror`, then `build.ps1 test-unit` and `test-component` on its test project | builds alone with 0 warnings; 8 and 10 pass |
| Durability | `build.ps1 test-durability`, then `test-durability -Integration` (PostgreSQL 17) | In memory: 53 of 53, in 80 seconds. On PostgreSQL: 106 of 107; `PostgreSqlCrashAtEveryWriteTests` ("Refund order 42.") failed once, after `checkpoint 3`, with the run ended `ModelFailed` (`model.bad_response`), while another session's sandbox containers were running on the same engine; the class run alone afterwards passed, 7 of 7. Handed to WP-4.13's owner as a possible timing fault under load |
| Unit and component, every project | `build.ps1 test-unit`, `test-component` | Unit: 1,218 of 1,218. Component: 1,403 pass, 1 skipped (`knowledge.retrieve`'s audit case); 2 failed in `Prism.Agents.PrismWorkflow.Tests` (`EmbeddedHostTests`, `AgentVersionTests`), in code another session was changing at the time (the host's instance store); 3 failures of `QuotaCeilingTests`, also being built at the time, passed on a fresh build. Not yet a green cell: run again once those sessions finish |
