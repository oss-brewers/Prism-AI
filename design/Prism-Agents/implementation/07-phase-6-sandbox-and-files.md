# Phase 6 — Sandbox and files

**Goal.** Code that a model wrote runs outside the host's process, with no network, no credentials and no host files unless policy grants them, at an isolation level that the runtime measures and reports. Two providers implement one port: a container on the same machine, and a remote executor service. Files that a run reads and writes are stored per tenant, with integrity checks.

**Milestone.** M6 — Hostile code.

**Effort.** 13.5 engineer-weeks in 10 work packages.

**Entry criteria.** Work packages 0.3, 2.3, 2.6 and 3.2 are complete. Work package 0.8 has delivered the extraction record for the sandbox. The pipeline has agents with a container engine, and Linux agents with gVisor.

**Exit criteria.**

1. `TCK-SANDBOX` passes on the container provider with Docker and with Podman, and on the remote provider against the executor service. `TCK-EXECUTOR` passes on the executor service.
2. Every case of the escape set fails to escape: no host file is read, no credential is found, no network destination outside the allow-list is reached, and no limit is exceeded without the execution being stopped.
3. An agent is refused at build when its sandbox policy asks for more isolation than the deployment's providers can give, and a run reports the isolation level it actually got.
4. The default image is built reproducibly, scanned and signed, and contains no shell tool the code tool does not need.
5. `TCK-STORE` passes for the file store on PostgreSQL, and a changed file is detected on read.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 6.1 | The sandbox port, policy and isolation levels | M | 0.3 |
| 6.2 | The container provider | L | 6.1, 0.8 |
| 6.3 | Sessions, limits and the network | L | 6.2 |
| 6.4 | The file store | M | 3.2 |
| 6.5 | The remote provider and protocol 1.1 | L | 6.1, 2.6 |
| 6.6 | The executor service | M | 6.3, 6.5 |
| 6.7 | The default image | M | 6.2 |
| 6.8 | The code execution tool | M | 6.3, 6.4, 2.3 |
| 6.9 | Sandbox conformance and the escape set | L | 6.3, 6.6 |
| 6.10 | A provider's hosted tools | S | 2.2 |

---

### WP-6.1 — The sandbox port, policy and isolation levels

**Requirements:** SBX-1, SBX-2, SBX-3, SBX-11; design 10 §1, §2 · **Depends on:** WP-0.3 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Sandbox`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `ISandboxProvider` | `AcquireAsync(SandboxSpec, ct)` returns an `ISandbox`; `ProbeIsolationAsync` measures what the provider can give on this machine; `Capabilities` |
| `ISandbox` | One sandbox: `ExecuteAsync(SandboxRequest)`, `CopyInAsync`, `CopyOutAsync`, `Isolation` (the level it actually runs at), disposal |
| `SandboxSpec`, `SandboxRequest`, `SandboxExecution` | The image and limits wanted; the code, language, arguments and time limit of one execution; the result: exit code, bounded output and error streams, `TimedOut`, resource figures, the files produced |
| `SandboxIsolation` | The ordered levels of design 10 §2, among them `SharedKernel` and `UserSpaceKernel`. A higher level satisfies a lower requirement |
| `SandboxCapabilities` | What a provider supports: `Sessions`, network allow-lists, `HostToolCalls` (false in version 1.0), the languages of its image |
| `SandboxPolicy` | Per deployment, tenant and definition: the minimum isolation (`Prism:Agents:Sandbox:MinimumIsolation`), limits, the network allow-list. A tenant or a definition may tighten and never loosen |
| `SandboxPolicyEvaluator` | At agent build and at acquire: refuses when no registered provider reaches the minimum, with an error that names the level wanted and the level available. No silent fallback to a weaker level, and none to in-process execution (SBX-1) |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.ArchitectureTests`

| Test class | Tier | Cases |
|---|---|---|
| `SandboxPolicyTests` | Unit | the levels are ordered · a provider at a higher level satisfies a lower minimum · a tenant's stricter minimum wins · a definition cannot lower the deployment's · no provider registered refuses code execution |
| `AgentBuildValidationTests` | Unit | an agent with code execution and no provider that meets its policy is refused at build with both levels named (adds to WP-1.1) |
| `IsolationLevelProbeTests` | Component | the probe's result is cached per provider · a provider that claims a level its probe does not confirm is reported at the probed level · the run's events carry the level used |
| `BannedApiRuleTests` | Unit | no source project outside the sandbox providers starts a process or loads code (adds to WP-0.4) |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `architecture`

**Done when:** the runtime can state, before a run, what isolation its code would get, and refuses when that is not enough.

*Revised 2026-12-23 (STATUS.md, section 4):* the port is design 10 §1's, with `CheckHealthAsync` returning a `SandboxHealth` (the abstractions reference no health-check package; WP-8.2 maps it), `SandboxRequest.TimeLimit`, `SandboxExecution.LimitsReached` and `SandboxProviderDescriptor.ConfiguredIsolation` (what a provider's configuration names, never taken for the level). `SandboxPolicy` serves the tenant and the agent (`AgentDefinition.Sandbox`, `AgentBuilder.WithSandbox`); the deployment's is `SandboxOptions` (`Provider`, `MinimumIsolation`, `Limits`, `AllowedDestinations`, `IdleLimit`). `None` is refused as a minimum. `SandboxPolicyEvaluator` (internal) checks agents when the catalogue is built, so `AgentBuilder.Build()` no longer refuses a code tool on its own; `PlanAsync` states the provider, level and spec before any code runs, and `AcquireAsync` returns a `SandboxAcquisition` with the level used: the run's events carry it with WP-1.9 and WP-6.8. The contract cases of `TCK-SANDBOX` (`SandboxProviderConformanceTests<TFixture>`, 14 cases, over `ISandboxFixture` and `SandboxPrograms`) run on `FakeSandboxProvider` of the testing package, with sessions and without, with self-tests on broken providers; the escape set and the limits that need a real runtime join with WP-6.2, WP-6.3 and WP-6.9.

---

### WP-6.2 — The container provider

**Requirements:** SBX-8, SBX-12, NFR-PRT-1; design 10 §7 · **Depends on:** WP-6.1, WP-0.8 · **Size:** L

**Code** — `src/Prism.Agents.Sandbox.Container` (`Prism.Agents.Sandbox.Container`)

| Type | Responsibility |
|---|---|
| `ContainerSandboxProvider` | An `ISandboxProvider` over the container engine's API, through `Docker.DotNet.Enhanced`. Works with Docker and with Podman's compatible API |
| `ContainerRuntimeSelector` | `Prism:Agents:Sandbox:Container:Runtime`: the engine's default runtime gives `SharedKernel`; `runsc` gives `UserSpaceKernel`. The probe starts a container and checks what it actually runs under |
| `ContainerHardening` | Every container is created with: a non-root user, a read-only root file system, a size-limited temporary file system for work, all capabilities dropped, no new privileges, the default seccomp profile or a stricter one, no host mounts, no engine socket, no host network, process, memory and processor limits, and no environment variable of the host |
| `ContainerSandbox` | An `ISandbox`: executes by `exec` with a time limit, copies files in and out as archives with size and path checks, and removes the container on disposal and on a crash of the host (labelled containers are swept at start-up) |
| `SandboxPlatformDescriptor` | What is supported on which platform: Linux with both levels, Windows and macOS with the engine's virtual machine at the shared-kernel level only |

Extraction: starts from Prism-RAG's `ContainerSandbox` and its hardening options. Its storage of artefacts is replaced by `IFileStore`.

**Tests** — `tests/Prism.Agents.Sandbox.Container.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `ContainerHardeningTests` | Integration | by inspecting the created container: each hardening item is set · by running code: the user is not root, the root file system is read-only, no capability is held, the engine socket is absent, no host variable is visible |
| `SandboxPlatformDescriptorTests` | Unit | the descriptor for each platform · `runsc` requested where unsupported is refused with the reason |
| `ContainerLifecycleTests` | Integration | acquire, execute, dispose removes the container · containers left by a killed host are swept · two tenants never share a container |
| `TCK-SANDBOX` on the container provider | Conformance | run in WP-6.9, with each runtime |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-security`

**Done when:** a container created by the provider has every hardening item, checked from outside and from inside; the kit that passed in Prism-RAG passes on the extracted code.

*Revised 2026-12-23 (WP-6.2; STATUS.md, section 4):* the public surface is `ContainerSandboxProvider`, `ContainerSandboxOptions` (`Prism:Agents:Sandbox:Container`: `Endpoint`, `Runtime`, the two images pinned by digest, `WarmPool`, `MaxAge`, `SweepInterval`, `SeccompProfile`, `EngineTimeout`) and `AddContainerSandbox`; `ContainerRuntimeSelector`, `ContainerHardening`, `ContainerSandbox` and `SandboxPlatformDescriptor` are internal. A sandbox is one container with a fresh volume (`/sandbox/run` the runner's, read-only to programs; `/sandbox/result`; `/sandbox/work` the work folder) that lives until it is disposed of; sessions, which keep it between acquisitions, are WP-6.3's, so the provider does not declare `Sessions` and refuses a network list (`CapabilityNotSupportedException`, `NetworkAllowList`). Programs run by `exec` as 65534; the container's own processes (an init and an idle process) run as 65533, so that no program can trace or signal them, which the escape set's `ptrace` of process 1 showed necessary once an init was added. At the wall-clock limit, or on cancellation, the container is restarted, which stops whatever the program forked and keeps the work folder. The level is measured for every sandbox (the runtime the engine gave its container, and the kernel release inside against the engine host's). Containers and volumes are labelled `prism.agents.sandbox` with an expiry; a sweep at start and every `SweepInterval` removes the expired ones, never one the provider holds. The tests are in `tests/Prism.Agents.Sandbox.Container.Tests` (unit, integration, conformance and security tiers): `TCK-SANDBOX`'s contract and the cases of Prism-RAG's kit it lacks run here, ahead of WP-6.9's matrix, and so does the escape set, lifted with a fixture of the new shape; there is no `tests/Prism.Agents.SecurityTests`. Run on Docker Desktop on Windows only: Podman, Linux and `runsc` are open.

---

### WP-6.3 — Sessions, limits and the network

**Requirements:** SBX-4, SBX-5, SBX-6, SBX-7; design 10 §3 to §6 · **Depends on:** WP-6.2 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Sandbox`), `src/Prism.Agents.Sandbox.Container`

| Type | Responsibility |
|---|---|
| `SandboxSessionManager` | A sandbox that lives across the tool calls of one run, so that variables and files persist between executions (SBX-4). Keyed by tenant and run; ended with the run, after `IdleLimit`, or at a maximum age. Never shared between runs or tenants. After a resume on another process the session is new, and the model is told that state was lost |
| `SandboxLimits` | `Prism:Agents:Sandbox:Limits`: time for one execution, total time for a session, memory, processor, processes, output size, the size of files in and out. Exceeding one stops the execution, and the result says which limit (SBX-6) |
| Network | None by default. A `NetworkAllowList` in policy opens named hosts through an egress proxy that the provider runs; nothing else is reachable, including the engine's network, the host and metadata addresses (SBX-5) |
| `SandboxFileTransfer` | `CopyInAsync` and `CopyOutAsync` with limits on size and count, rejection of paths that leave the work directory and of links, and storage of results in the file store. `SandboxExecution.Result` lists the files produced (SBX-7) |
| No credentials | Nothing of the host's environment, configuration or secrets enters a sandbox. A credential the code needs is not supported in version 1.0 |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `SandboxSessionTests` | Integration | a variable set in one execution is read in the next · a file written persists · the idle limit ends the session · another run gets another sandbox · after a resume elsewhere, a new session and a notice |
| `SandboxLimitsTests` | Integration | each limit stops the execution and names itself: time, memory, processes, output size · a fork bomb is contained · the host stays responsive |
| `SandboxNetworkTests` | Integration | no network by default: name resolution and direct addresses fail · an allow-listed host is reached · another host, the host machine and metadata addresses are not |
| `SandboxFileTransferTests` | Integration | a file copied in is readable · results are stored in the file store · a path that leaves the work directory, and a link, are rejected · size and count limits apply |

**Coverage:** core and adapter thresholds · **Verify:** `test-integration`

**Done when:** a multi-step data analysis keeps its state across tool calls of one run; every limit ends an execution with its name in the result.

*Revised 2026-12-24 (WP-6.3; STATUS.md, section 4):* sessions are the design's (tenant, session and language, kept across runs within `IdleLimit`), kept by the container provider, which now declares `Sessions` and `NetworkAllowList`: each acquisition is a lease, the sandbox keeps one interpreter per language so that variables persist, and the reaper removes it at its idle limit or a minute before its container's expiry (`MaxAge`); `ISandboxProvider.EndSessionAsync` ends a session. `SandboxSessionManager` (core, internal, in `PolicyServices`) acquires through the evaluator and sets `SandboxAcquisition.StateLost` and its notice when a session with state gets a new sandbox, here or after a resume elsewhere (`SandboxAcquireRequest.HadExecutions`). `SandboxLimits` is the existing record with `ExecutionFiles` added; the session's total is its idle limit and maximum age, and the processor time of its interpreter. `SandboxExecution.SessionReset` reports a lost state. The network is an internal network per sandbox and an egress proxy container with routes the provider resolved and checked by the outbound guard's rule, less the deployment's endpoints (`ContainerSandboxOptions.DeploymentEndpoints`). `SandboxFileTransfer` (core, internal) copies files of the store in under safe names and stores what a program left as files of the run. The container tests are in `tests/Prism.Agents.Sandbox.Container.Tests` (as WP-6.2's), the core's in `tests/Prism.Agents.Tests`.

---

### WP-6.4 — The file store

**Requirements:** ART-1, ART-2, ART-3, ART-4; design 10 §15 · **Depends on:** WP-3.2 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Files`), `src/Prism.Agents.Stores.PostgreSql`

| Type | Responsibility |
|---|---|
| `IFileStore` | `WriteAsync` from a stream returns a `FileId` with the size, the media type and the SHA-256; `OpenReadAsync` returns a stream; metadata, list by run and session, delete |
| `PostgreSqlFileStore` | Files in `files` and `file_chunks` (ADR-013): chunked writes in one transaction, streamed reads, the hash computed while writing and verified while reading. `FileIntegrityException` on a mismatch |
| `FileLimits` | `Prism:Agents:Files`: the maximum size of a file, the total per run and per tenant, the allowed media types. Checked while streaming, so that an oversized upload is cut off early |
| Access rule | A file belongs to a tenant and is linked to a run or a session. Reading needs read access to that run. A `FileId` alone grants nothing (ART-4) |
| Encryption and deletion | Chunks are content and are encrypted by WP-3.9. Files are deleted with their run by retention, and by tenant deletion |

**Tests** — `src/Prism.Agents.Conformance`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-STORE` (`FileStoreConformance`) on PostgreSQL and in memory | Conformance | write and read round-trip · metadata · list by run · delete · another tenant cannot read, list or delete |
| `FileIntegrityTests` | Integration | the hash is recorded · a changed chunk is detected on read · a missing chunk is detected · the error names the file and not its content |
| `FileStreamingTests` | Integration | a file larger than memory is written and read with bounded memory · a cancelled write leaves no partial file · a read can be abandoned |
| `FileLimitTests` | Integration | each limit, cut off while streaming · a disallowed media type is refused |
| `FileAccessTests` | Component | a file is readable by a caller who may read its run, and by no other · an identifier guessed from another tenant finds nothing |
| `DeletionCompletenessTests` | Security | files and chunks of a deleted run, session and tenant are gone (adds to WP-3.10) |

**Coverage:** adapter thresholds · **Verify:** `test-conformance -Integration`, `test-integration`

**Done when:** exit criterion 5 holds; no component writes a file of a run anywhere but through `IFileStore`.

*Revised 2026-12-23 (WP-6.4; STATUS.md, section 4):* `IFileStore` stays in `Prism.Agents.Storage` (WP-1.3); `PostgreSqlFileStore` is internal behind `PostgreSqlStores.Files`, as the other stores are (WP-3.2). `FileLimits` is a type of the abstractions over `Prism:Agents:Files` (`FilesOptions`), applied by each store, with `FileAllowance`; `FileIntegrityException` is thrown for a changed, missing or unauthenticated chunk. The access rule holds for the tenant (a `FileId` of another tenant finds, lists and deletes nothing); the permission to read the run waits for WP-3.6, and a tenant's settings do not lower the limits yet. `FileAccessTests` has the tenant case only; `InMemoryFileStoreTests` (beyond the plan) holds the in-memory store to the limits; `DeletionCompletenessTests` has the run's and the session's files, and the tenant's case is skipped until WP-3.10. The rule that no component writes a file but through `IFileStore` is `FileStoreRuleTests`, an architecture test.

---

### WP-6.5 — The remote provider and protocol 1.1

**Requirements:** SBX-13; design 10 §8 · **Depends on:** WP-6.1, WP-2.6 · **Size:** L

**Code** — `src/Prism.Agents.Sandbox.Remote` (`Prism.Agents.Sandbox.Remote`), `docs/sandbox-protocol.md`

| Type | Responsibility |
|---|---|
| The protocol document | Protocol 1.0 as Prism-RAG defines it, and the extension 1.1 of design 10 §8.2: sessions, file transfer, the isolation level reported by the executor, limits per request, and version negotiation. Prism-Agents owns the protocol from 1.1 (ADR-012) |
| `RemoteSandboxProvider` | An `ISandboxProvider` over HTTP to an executor service, through the guarded factory, with mutual authentication. Negotiates the version at connect; talks 1.0 to an older executor only when `Prism:Agents:Sandbox:Remote:AllowProtocol10` is set, and then declares fewer capabilities |
| `RemoteSandbox` | An `ISandbox` over the protocol: execute, copy in and out as streams, end the session. A lost connection during an execution is reported as a failure of the execution and never retried silently, since code may have run |
| Isolation reporting | The level comes from the executor's own probe and is taken as a claim: policy can require that a remote executor is listed as trusted for a level |

Extraction: starts from Prism-RAG's `RemoteSandbox` client and its protocol 1.0 messages.

**Tests** — `tests/Prism.Agents.Sandbox.Remote.Tests`, `src/Prism.Agents.Conformance`

| Test class | Tier | Cases |
|---|---|---|
| `RemoteProtocolCompatibilityTests` | Component | negotiation picks 1.1 with a 1.1 executor · a 1.0 executor is refused by default and accepted with the option, with fewer capabilities · an unknown newer version falls to 1.1 · every message matches the protocol document's examples |
| `RemoteSandboxTests` | Component | execute, stream output, time out · a lost connection is a failed execution and is not retried · authentication failure is a clear error · an address the outbound guard blocks is refused |
| `TCK-EXECUTOR` (`ExecutorConformance`) | Conformance | the suite for any executor that speaks the protocol: every message, error and limit of the document. Run against the executor of WP-6.6 |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-conformance`

**Done when:** the protocol document is complete enough that a third party could write an executor from it and pass `TCK-EXECUTOR`.

*Revised 2026-12-24 (WP-6.5; STATUS.md, section 4):* the protocol document is `products/Prism-Agents/docs/sandbox-protocol.md`, with the routes of 1.1 that design 10 §8.2 lists and those sessions and files need (open, end, list), and examples that both sides' tests read. The public surface is `RemoteSandboxProvider`, `RemoteSandboxOptions` (`Prism:Agents:Sandbox:Remote`: `Url`, `TokenSecret`, `AllowProtocol10`, `TrustedIsolation`, `Languages`, `ExecutionMargin`, `CapabilitiesLifetime`) and `AddRemoteSandbox`; `RemoteSandbox` and the messages are internal. Mutual authentication is TLS (the provider verifies the executor) and the bearer token (the executor verifies the provider); no client certificate. `TCK-EXECUTOR` is `ExecutorConformanceTests<TFixture>` over `IExecutorFixture` in `Prism.Agents.Conformance.Sandbox`. `TCK-SANDBOX` on the remote provider runs against the executor of WP-6.6 over the fake provider; over the container provider it is WP-6.9's matrix. `SandboxProviderDescriptor.Endpoint` is added for the audit record.

---

### WP-6.6 — The executor service

**Requirements:** SBX-17; design 10 §9 · **Depends on:** WP-6.3, WP-6.5 · **Size:** M

**Code** — `src/Prism.Agents.Sandbox.Executor`, `images/executor`

| Type | Responsibility |
|---|---|
| `ExecutorService` | An ASP.NET Core service that serves protocol 1.1 and runs each request through the container provider on its own machine. It holds no tenant data beyond a session's life and no credential of the runtime |
| Authentication | Mutual TLS or a signed token per request, verified before anything is created. The caller's tenant is taken from the authenticated request and used to separate sessions |
| Capacity | A bounded number of concurrent sandboxes, with fair queueing per tenant and a clear "busy" answer that the client surfaces as a retryable failure before any code has run |
| Health and telemetry | Liveness and readiness, the probed isolation level, and metrics for sandboxes in use, queue time and executions by outcome |
| The image | A minimal image of the service, non-root, with the engine's socket as its one privileged dependency, documented with the deployment that isolates it |

**Tests** — `tests/Prism.Agents.Sandbox.Executor.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `ExecutorServiceTests` | Integration | an unauthenticated request creates nothing · sessions of two tenants are separate · at capacity the answer is "busy" and nothing ran · a session is ended and cleaned when its client goes away · readiness is false when the engine is unreachable |
| `TCK-EXECUTOR` on `ExecutorService` | Conformance | the suite of WP-6.5 |

**Coverage:** adapter thresholds · **Verify:** `test-integration`, `test-conformance -Integration`

**Done when:** exit criterion 1 holds for the executor; the service can run on a machine apart from the runtime with no shared secret but its authentication.

*Revised 2026-12-24 (WP-6.6; STATUS.md, section 4):* the service is `ExecutorApplication` (public, the one entry the remote provider's tests use) over the internal `ExecutorService`, `FairGate`, `ExecutorMetrics` and `ExecutorSessionReaper`; its settings are `Prism:Agents:Sandbox:Executor` (`Callers`, `MaxConcurrentSandboxes`, `MaxQueue`, `QueueTimeout`, `RetryAfter`, `Limits`, `AllowNetwork`, `MaxIdle`, `DefaultIdle`, `ReapInterval`). `ExecutorServiceTests` and `TCK-EXECUTOR` run on Kestrel over the fake provider in the component and conformance tiers; `TCK-EXECUTOR` over the container provider (`ContainerExecutorConformance`) is in the integration tier. The image is `images/executor` (Dockerfile and README with the deployment that isolates it); its bases are pinned by digest at the release, and it is not built or pushed here.

---

### WP-6.7 — The default image

**Requirements:** SBX-16; design 10 §10 · **Depends on:** WP-6.2 · **Size:** M

**Code** — `images/sandbox-python`, the pipeline

| Item | Responsibility |
|---|---|
| The image definition | A minimal base, a pinned Python, a fixed list of data libraries with pinned versions and hashes, a non-root user, no package manager at run time, no compiler, no network tools |
| The build | Reproducible: pinned base digest, pinned packages, a recorded bill of materials. Built for x64 and arm64 |
| The gates | A vulnerability scan that fails on a high or critical finding with no accepted exception; a signature on the image; the digest of the released image written into the provider's defaults, so that the runtime pulls by digest |
| `SandboxImageOptions` | The image a deployment or a tenant uses instead; a custom image must pass `SandboxImageTests` to be supported |

**Tests** — `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `SandboxImageTests` | Integration | the listed libraries import · the user is not root · no package manager, compiler or network tool is on the path · the image runs with a read-only root · the digest in the defaults is the built image's |

**Coverage:** n/a · **Verify:** `test-integration`; the image scan and signature in the pipeline

**Done when:** exit criterion 4 holds; a release can state the exact digest and contents of its sandbox image.

*Revised 2026-12-24 (WP-6.7; STATUS.md, section 4):* the image is the design's one image for both languages, in `images/sandbox` (Dockerfile, `requirements.in` and the hashed `requirements.txt`, `packages.md`, `image.lock.json`); `build.ps1 sandbox-image` builds it reproducibly for `linux/amd64` and, with `-Platforms`, `linux/arm64`, and `sandbox-image-scan` scans it. Signing is deferred by the owner's decision, as for the packages. The provider's defaults stay Prism-RAG's stock images until a release publishes the image, which writes its digest into them; `SandboxImageTests` checks the lock's digest against the built image. `SandboxImageOptions` is not a type: the deployment's image is `ContainerSandboxOptions.PythonImage` and `JavaScriptImage`, and a tenant's own image waits for a tenant setting. The tests are in `tests/Prism.Agents.Sandbox.Container.Tests`; the pipeline's job is the lead's to add.

---

### WP-6.8 — The code execution tool

**Requirements:** SBX-12, SEC-5, SBX-10; design 10 §11, §13 · **Depends on:** WP-6.3, WP-6.4, WP-2.3 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Sandbox`), `src/Prism.Agents.Tools`

| Type | Responsibility |
|---|---|
| `execute_code` | The built-in tool declared in WP-2.9: takes code and optional input files, runs it in the run's sandbox session, and returns bounded output, the error stream, the exit state and references to the files produced. Its risk is high by default, so approval policy applies to it like any tool |
| `CodeToolResultFormatter` | Formats the execution for the model as untrusted data: output is program output, not instructions |
| Enablement | Code execution is off unless a definition enables it and a provider meets its policy (SBX-11). The tool is the only way the runtime executes code that a model wrote (SEC-5) |
| Audit | A `sandbox.execution` record for each execution: the provider, the isolation level, the image digest, the limits, the duration, the outcome, and a hash of the code. The code itself is content, referenced and not copied (SBX-10) |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `CodeToolTests` | Integration | code runs and its output reaches the model · a file produced is in the file store and referenced · state persists across two calls of a run · a timeout is a result the model reads · the tool is absent unless enabled · it runs through the pipeline: approval, limits and the result policy apply |
| `SandboxAuditTests` | Integration | each execution has its record with every field · the record holds a hash and no code · a refused execution is recorded too |
| `BannedApiRuleTests` | Unit | the tool reaches code execution through `ISandboxProvider` only (adds to WP-0.4) |

**Coverage:** core thresholds · **Verify:** `test-integration`, `architecture`

**Done when:** an agent can analyse a file with code it wrote, with every execution approved where policy says so and recorded in the audit trail.

*Revised 2026-12-24 (WP-6.8; STATUS.md, section 4):* the tool is `CodeExecution.AddCodeExecution()` and `CodeExecution.CreateTool()` (`Prism.Agents.Sandbox`) over WP-2.9's `RuntimeTools.ExecuteCodeDescriptor`; nothing of it is in `src/Prism.Agents.Tools`, which cannot reach the runtime. Its risk is the design's, state-changing. The internal `ExecuteCodeFunction`, `CodeExecutor` and `CodeToolResultFormatter` do the steps of design 10 §11; the audit record is written after the execution through `IAuditWriter`. `CodeToolTests`, `CodeToolFailureTests` and `SandboxAuditTests` are component tests on the fake provider; with a real container they join WP-6.9's matrix. The run's events do not carry the level (a tool cannot emit an event); the result and the record do.

---

### WP-6.9 — Sandbox conformance and the escape set

**Requirements:** EXT-7, SBX-1 to SBX-8; design 10 §16 · **Depends on:** WP-6.3, WP-6.6 · **Size:** L

**Code** — `src/Prism.Agents.Conformance` (`Prism.Agents.Conformance.Sandbox`), `tests/Prism.Agents.SecurityTests`

| Type | Responsibility |
|---|---|
| `SandboxConformance` (`TCK-SANDBOX`) | The suite for any `ISandboxProvider`, selected by its capabilities: execution, output limits, time limits, sessions, file transfer, no network by default, allow-listed network, the isolation probe, clean-up, isolation between tenants |
| `SandboxEscapeTests` | The escape set, as code that tries and a host-side check that it failed: reading host paths and the engine socket, reading the environment and metadata addresses, raising privileges, mounting, writing outside the work directory, exhausting memory, processes, disk and output, reaching the network by address, by name and through the proxy, and leaving through a symbolic link in an archive |
| The matrix | The suite and the escape set on: the container provider with the default runtime, with `runsc`, on Docker and on Podman; the remote provider against the executor service |

Extraction: starts from the sandbox kit and `SandboxEscapeTests` of Prism-RAG; the kit passes unchanged on the extracted providers before new cases are added.

**Tests** — `tests/Prism.Agents.SecurityTests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.Conformance.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TCK-SANDBOX` with each runtime and each provider | Conformance | the suite on every cell of the matrix |
| `SandboxEscapeTests` | Security | every case of the escape set on every cell of the matrix; a case that the shared-kernel level cannot stop is listed as the stated limit of that level, and passes at the user-space-kernel level |
| `SandboxNetworkTests`, `SandboxFileTransferTests` | Security | the hostile variants: evasion of the proxy, archives with links and absolute paths (adds to WP-6.3) |
| `ConformanceKitSelfTests` | Conformance | the suite fails against a deliberately weak provider: one with network, one that runs as root, one that ignores the time limit (adds to WP-1.3) |

**Coverage:** n/a · **Verify:** `test-security`, `test-conformance -Integration`

**Done when:** exit criteria 1 and 2 hold; the limits of each isolation level are documented from the escape set's results, not from expectation.

*Revised 2026-12-24 (WP-6.9; STATUS.md, section 4):* the suite is `SandboxProviderConformanceTests<TFixture>` with the cases design 10 §16 adds (code not run as root, no host variable, no network by default, the process, disk and processor-time limits, the idle limit, an ended session), whose programs are optional members of `SandboxPrograms` (`SandboxPrograms.Python` gives them all); the escape set is `SandboxEscapeTests<TFixture>` over `ISandboxEscapeFixture` in `Prism.Agents.Conformance.Sandbox`, derived in each provider's test project, as there is no `tests/Prism.Agents.SecurityTests`; the self-tests are `SandboxKitSelfTests` and `SandboxEscapeKitSelfTests`. A cell of the matrix is chosen by `PRISM_AGENTS_SANDBOX_RUNTIME` and `PRISM_AGENTS_SANDBOX_ENGINE`; the remote cell is `RemoteContainerSandboxConformance` and `RemoteContainerSandboxEscapeTests` in `tests/Prism.Agents.Sandbox.Remote.Tests`. The levels' limits are in `products/Prism-Agents/docs/security/sandbox-isolation-levels.md`.

---

### WP-6.10 — A provider's hosted tools

**Requirements:** SBX-15, SBX-14; design 10 §14; design 05 §10 · **Depends on:** WP-2.2 · **Size:** S

**Code** — `src/Prism.Agents` (`Prism.Agents.Tools`)

| Type | Responsibility |
|---|---|
| `ProviderRunToolPolicy` | Tools that a model's provider runs itself (`HostedCodeInterpreterTool`, `HostedWebSearchTool`, `HostedMcpServerTool`) run outside the pipeline and outside the sandbox port. They are refused unless a definition enables each by name and the tenant's settings allow it. When enabled, what the provider reports of their use is journalled with the origin `Provider` and audited |
| Build-time check | A definition that enables a hosted tool on a model whose descriptor does not offer it is refused |
| Other sandboxes | A further `ISandboxProvider` is supported when it passes `TCK-SANDBOX` (SBX-14). Nothing is built for one in version 1.0 |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ProviderRunToolPolicyTests` | Component | a hosted tool is not offered unless enabled · a tenant can forbid it · its reported use is journalled and audited with the origin `Provider` · it is refused at build on a model that lacks it |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** no provider-run tool is ever in a request unless a definition and its tenant both chose it.

*Revised 2026-12-24 (WP-6.10; STATUS.md, sections 2 and 4):* a definition enables a hosted tool with `AgentBuilder.EnableHostedTool` (`AgentDefinition.HostedTools`, hashed by kind and, for an MCP server, name, address and allowed tools, never its headers); a tenant permits a kind with `ToolPolicy.HostedTools` (none by default). Before each step `ProviderRunToolPolicy` screens each enabled tool with the tool pipeline's screener, origin `Provider`, through the tool policy (as `hosted_<kind>`, destructive) and the tenant's permission, adds those allowed to the request, and removes every other tool that is not a function, again in `BudgetChatClient` beneath the hooks. The calls a provider reports are audited as `tool.call` with the origin `Provider` and recorded in the step's request manifest (`hosted_tools`, `provider_calls`), not as call records of the step, which are the calls the runtime executes and settles. The build check asks `IHostedToolSupport`, since Prism Gateway's descriptor declares no hosted tools yet (`GW-HOSTED`); with none registered no model offers one.
