
*Revised 2026-12-23 (WP-6.1):* the deployment's policy is `Prism:Agents:Sandbox` (`Provider`, `MinimumIsolation`, `Limits`, `AllowedDestinations`, `IdleLimit`); a tenant's is `TenantSettings.Sandbox` and an agent's `AgentDefinition.Sandbox`, both `SandboxPolicy`. The minimum in effect is the highest of the three, the limits the lowest and the destinations those all allow; a tenant's lower minimum is refused when written (`settings.exceeds_deployment`), an agent's is simply outranked. `None` is not a minimum. A probe that fails is not cached, and no code runs until a probe succeeds.

*Revised 2026-12-23 (WP-6.1):* `CheckHealthAsync` returns a `SandboxHealth` (healthy, and why not), since the abstractions reference no health-check package; the health check of WP-8.2 maps it. `SandboxRequest` has a `TimeLimit` below the sandbox's, `SandboxExecution` names the limits it reached (`LimitsReached`), and `SandboxProviderDescriptor` has `ConfiguredIsolation`, the level the provider's configuration names, which is never taken for the level. Code tools are checked against the providers when the host builds its catalogue, not by `AgentBuilder.Build()`, which has no host.
# 10 — Sandbox and Files

Code that a model or a user wrote runs only inside a sandbox, behind one provider interface (SEC-5, SBX-1). Version 1.0 ships a code execution tool for Python and JavaScript, two sandbox providers, an executor service, a default image, and the file store that carries files in and out (decision D6). This document specifies them. It satisfies sections 7.12, 7.13 and 10 of the requirements.

The code is treated as hostile. Text that a model reads — a document, a web page, a tool result — can steer what it writes.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. The model and the port

*Revised 2026-12-24 (WP-6.3):* the port gains `ISandboxProvider.EndSessionAsync(tenant, session, ct)`, with a default that ends nothing for a provider that keeps nothing, and `SandboxExecution.SessionReset`, protocol 1.1's `sessionReset`: what earlier executions kept in memory was lost, by a restart at a limit or an interpreter that ended, and the files remain. `SandboxLimits.ExecutionFiles` (64) bounds the files copied in for one execution and out after it.

![The sandbox: the code tool asks the provider port for a sandbox that belongs to one tenant and one session; a container provider runs it through a container engine with the runtime chosen by configuration, and a remote provider sends it to an executor pool on separate machines; files enter and leave through the file store](images/sandbox-architecture.svg)

*Figure 1. The sandbox, its two providers and the file store.*

```csharp
namespace Prism.Agents.Sandbox;

public enum SandboxIsolation { None = 0, SharedKernel = 1, UserSpaceKernel = 2, VirtualMachine = 3 }

public interface ISandboxProvider
{
    SandboxProviderDescriptor Descriptor { get; }                            // id, languages, capabilities, platforms
    ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct);   // what the runtime really is (SBX-3)
    ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct);
    ValueTask<HealthReport> CheckHealthAsync(CancellationToken ct);
}

public interface ISandbox : IAsyncDisposable                                 // one tenant, one session
{
    string Id { get; }
    SandboxIsolation Isolation { get; }                                      // as established for this sandbox
    string ImageDigest { get; }
    bool IsNew { get; }                                                      // false when the session's sandbox was kept
    ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct);
    ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct);
    ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct);
    ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct);
}

public sealed record SandboxSpec(TenantId Tenant, SessionId Session, string Language, SandboxIsolation MinimumIsolation,
    SandboxLimits Limits, SandboxNetwork Network, TimeSpan IdleLimit);

public sealed record SandboxRequest(string Language, string Code)
{
    public IReadOnlyDictionary<string, JsonElement> Inputs { get; init; } = new Dictionary<string, JsonElement>();
}

public sealed record SandboxExecution(int ExitCode, string StandardOutput, string StandardError, JsonElement? Result,
    TimeSpan Duration, bool TimedOut, bool OutputTruncated);

[Flags] public enum SandboxCapabilities
{
    None = 0, FileInput = 1, FileOutput = 2, Sessions = 4, NetworkAllowList = 8, StreamedFiles = 16, HostToolCalls = 32
}
```

| Rule | Design |
|---|---|
| One interface (SBX-1) | The code tool reaches a sandbox through `ISandboxProvider` and nothing else. No package of the framework executes model-written or user-written code in the host process or directly on the host. A banned-API rule keeps process start, dynamic compilation and dynamic assembly loading out of every package but the providers |
| No provider, no code (SBX-11) | Without a registered provider the code tool does not exist. Building an agent that names it fails with `sandbox.unavailable`, and the error says which package to add. There is no fallback |
| From one execution to a session | Prism-RAG's port runs one program and returns. This port acquires a sandbox, runs any number of programs in it, and disposes of it. A provider that keeps nothing between executions implements `AcquireAsync` as "make a new one" and does not declare `Sessions` |

## 2. Isolation levels and policy

| Level | Meaning | Example runtimes |
|---|---|---|
| Shared kernel | The sandbox shares the host's kernel. One kernel flaw exposes the host | An OCI engine's default runtime |
| User-space kernel | System calls are served by a kernel in user space | gVisor |
| Virtual machine | Each sandbox has a kernel of its own in a virtual machine | Kata Containers |

**Policy sets the minimum (SBX-2).**

| Aspect | Design |
|---|---|
| Where it is set | `Prism:Agents:Sandbox:MinimumIsolation` for the deployment. A tenant's settings may raise it and cannot lower it |
| The default | User-space kernel in a multi-tenant deployment. Shared kernel where the host declared itself single-tenant |
| Refusing | A provider whose probed level is below the minimum is refused when an agent with the code tool is built, and again for every sandbox, with `sandbox.isolation_too_low`. The error names the level found and the level required |
| Lowering on purpose | An operator can set the minimum to shared kernel in a multi-tenant deployment. The start-up log says so at warning level, every time |

**The level that is reported is the level that runs (SBX-3).** A provider does not repeat its configuration.

| Provider | How the level is established |
|---|---|
| Container | After a sandbox's container is created, the provider reads from the engine which runtime that container was given, and maps the runtime's name to a level. It then runs a check inside the sandbox: the kernel release that the sandbox sees is compared with the kernel release of the engine's host. If they are the same, the level is shared kernel whatever the runtime is called. A runtime the map does not know is shared kernel |
| Remote | What the executor reports for the sandbox. An executor that reports nothing is shared kernel (section 8) |

`ProbeIsolationAsync` does this once with a throw-away sandbox, for the build-time check. `ISandbox.Isolation` is the result for one sandbox, and is what the audit record states.

## 3. Sessions

*Revised 2026-12-24 (WP-6.3; implementation/STATUS.md, section 4):* as built on the container provider, which declares `Sessions`. The key is the tenant, the session and the language, which names the image. Each acquisition is a lease of the kept sandbox; giving it back keeps it. A kept sandbox is not leased again, and is replaced, when its spec's limits, network or minimum level differ, when it has been idle for its `IdleLimit`, or when an execution could not finish a minute before its container's expiry (`MaxAge`, one hour, from the container's making, so a pooled container's session is shorter); a reaper every 15 seconds, and every acquisition, removes the idle and the expiring, never one in use. Ending a session (`EndSessionAsync`) removes its sandboxes at once, or when the lease in use is given back. What a program defined persists because each sandbox keeps one interpreter per language: the first execution starts it, and each execution's client asks it, over a socket in the temporary folder, to run the program in the globals earlier programs left. The core's `SandboxSessionManager` acquires through the policy evaluator and says when a session that had state got a new sandbox (`StateLost`, with the notice for the model): in this process, or, as the caller says from the session's history, in another before the run resumed here. The plan's key of a run is the design's session, which outlives a run within its idle limit.

*Revised 2026-12-24 (WP-9.4, finding R-13; implementation/STATUS.md, section 4):* the container provider holds at most `Prism:Agents:Sandbox:Container:MaxSandboxes` sandboxes (32), kept or in use, and `MaxSandboxesPerTenant` (8) for one tenant; for the executor a tenant is a caller. The room is checked before a sandbox is made. When it is full, the kept session unused the longest gives way, removed with its files as at its idle limit: the tenant's own for the tenant's room, anyone's for the provider's, since each tenant is already held to its own. When every sandbox of the room is in use, the acquisition is refused with a `ThrottledPortException` that names the setting, which the code tool reports as `sandbox.unavailable` (busy) and the executor as 429 `busy` with `Retry-After`. Nothing is made and nothing runs.

A sandbox belongs to one tenant and one session (SBX-4).

| Rule | Design |
|---|---|
| Key | Tenant, session and image. `AcquireAsync` returns the sandbox kept for that key, or makes one |
| Kept between steps and runs | Up to `IdleLimit` without use, ten minutes by default, and at most one hour in all |
| Destroyed with its files | A reaper removes a sandbox when either limit passes, and at the end of a session. The provider marks each sandbox with its tenant, its session and its expiry, so that a process that starts after another died can find and remove what was left |
| Never given to another | The key is the only way to a sandbox. Nothing hands one tenant's or one session's sandbox to another, and the conformance suite tries |
| A pool | May hold only sandboxes that have never run code. The container provider keeps a small pool of created, unstarted containers per image and limit set; one is bound to a tenant and a session when it is taken, and never returns |
| Several instances | A container lives on the host that made it. A run that resumes on another instance gets a new sandbox. What must survive that is files, and files do: every output is copied to the file store after each execution, and the session's files are copied into a new sandbox (section 11). What a program kept in memory is gone, and the tool's result says that the sandbox was reset |

## 4. Limits

*Revised 2026-12-24 (WP-6.3):* as built on the container provider, a limit reached is named in `LimitsReached` from the container's own counters, read after each execution by the language's interpreter as the container's user (65533), and from the exit code: `MemoryBytes` by an out-of-memory kill, `Processes` by a refused fork, `CpuTime` by `SIGXCPU` (exit code 152, the soft limit a second below the hard one), `WorkDiskBytes` by a work folder at its size or `SIGXFSZ` (153), `TempDiskBytes` by a full temporary folder, `WallClock` and `OutputBytes` as before. The processor-time limit holds for each process, the session's interpreter included, so it bounds the processor time of a session's state; one execution's is bounded by the wall clock and the processors. At the process limit the container is restarted, as at the wall clock, so that what the program forked stops with it. The files of one execution are bounded at copy by `FileBytes`, `ExecutionFileBytes` and `ExecutionFiles`, and a path through a link is refused both ways. The work folder is not a sized volume: its size is checked after each execution, and each file by the file-size limit (see the revision for finding R-12 below).

*Revised 2026-12-24 (WP-9.4, finding R-12; implementation/STATUS.md, section 4):* the work folder is also held between executions. Every 15 seconds the provider's reaper measures the work folder of every sandbox it holds, in use or not. When the work folder holds `WorkDiskBytes` or more, the provider restarts the container, which stops every process in it, a process that outlived its execution and the session's interpreter among them. It then ends the session: the sandbox is removed with its files at once, or when its lease is given back. An execution under way ends with `WorkDiskBytes` among its limits reached and `SessionReset`, and a lease of the ended session runs nothing more. A sized volume is available where the engine supports one: `Prism:Agents:Sandbox:Container:SizedWorkVolume` makes each volume with the local driver's `size` option, which an XFS data root with project quotas holds. It is off by default, because other engines refuse the option.

Each execution has finite default limits (SBX-6). A tenant's policy can lower them.

| Limit | Default | In a container |
|---|---|---|
| Processors | 1 | The engine's CPU quota |
| Processor time | 60 seconds | A limit on the processes' CPU time |
| Memory | 512 MiB, swap included | The engine's memory limit, with swap set equal so that none is added |
| Processes | 64 | The engine's process limit |
| Disk | 256 MiB for the work folder, 64 MiB for the temporary folder | A sized volume where the engine supports one, and a file-size limit on the processes; the temporary folder is a sized memory file system |
| Wall-clock time | 60 seconds | The provider stops the program at the limit, and reports `TimedOut` |
| Output | 1 MiB for each of the two streams | The provider keeps the first megabyte and goes on reading and discarding, so a flood cannot block the program or fill memory |
| A file | 16 MiB in, 16 MiB out | Checked at copy |
| Files of one execution | 64 MiB | Checked at copy |

The keys are under `Prism:Agents:Sandbox:Limits`. A limit that was reached is in the execution's result and in its audit record.

## 5. Network

*Revised 2026-12-24 (WP-6.3; implementation/STATUS.md, section 4):* as built on the container provider, which declares `NetworkAllowList`. A sandbox with a list joins an internal network of its own (no route, and `inhibit_ipv4`, so the engine's host has no address on it), with the resolver set to an address that answers nothing (`192.0.2.1`); its one neighbour is its proxy, a container of the sandbox image's Python, hardened as a sandbox is, on that network and on the provider's egress network, whose containers cannot reach each other. The provider resolves each listed name on the host when the sandbox is made and keeps the addresses the outbound guard's rule allows (`PublicAddress.IsPublic`), less every address of the deployment's endpoints (`Prism:Agents:Sandbox:Container:DeploymentEndpoints`, the engine's address, and the hosts of the PostgreSQL stores' connection strings); the proxy connects only to those, by `CONNECT` or an absolute `http` request, and resolves nothing itself, so no answer can rebind a name; a listed name with no allowed address is refused by the proxy. The usual proxy variables are set in the sandbox. The deployment's `AllowedDestinations` refuses a loopback name or an address that is not public when the settings are read. The addresses are those of the sandbox's making, for its life.

*Revised 2026-12-24 (WP-9.4, finding R-14; implementation/STATUS.md, section 4):* the proxy also holds a request to the listed site, against domain fronting. The `Host` header of an absolute request, and of the first request of a plain tunnel, must name the listed host and, where it names a port, the listed port. Otherwise the answer is 403. Where no `Host` header is given, the proxy adds one, and it closes the connection after the request. A TLS tunnel's ClientHello must name the listed host as its server name, and a hello that names another, or none, is closed before a byte reaches the destination. A destination listed by address takes any server name. What travels inside TLS is out of the proxy's sight: an HTTPS request's `Host` header, a TLS session inside another, and the inner name of an encrypted ClientHello. This residual is in `docs/security/sandbox-isolation-levels.md`.

| Rule (SBX-5) | Design |
|---|---|
| None by default | A sandbox has no network interface but its own loopback |
| Named destinations | A tenant's policy can allow destinations, each a host and a port, within the deployment's own list. A provider that cannot enforce a list does not declare `NetworkAllowList`, and a request that needs one is refused |
| How a list is enforced | The sandbox joins a network that routes nowhere except to an egress proxy that the provider starts for it. The proxy accepts a connection only to a listed host and port, resolves the name itself, and applies the refusal rules of the outbound guard to the address ([06](06-tools-and-guardrails.md), section 8). The sandbox has no resolver of its own |
| Never reachable | The host's loopback interface, the container engine, cloud metadata addresses and the framework's database. With no network there is no route to any of them. With a list, each is a private or link-local address that the proxy refuses, and none of them can be put on a list: the policy check refuses a destination that resolves into those ranges. The proxy also refuses, by address, every endpoint that the deployment itself is configured with, the database and the container engine first among them, so that a database at a public address is as far out of reach as one at a private address |
| The engine's socket | Is never mounted into a sandbox |

## 6. What enters and what leaves

| Rule (SBX-7) | Design |
|---|---|
| Environment | A sandbox gets a fixed, minimal environment: a path, a home folder, a locale. No variable of the host's is passed on |
| Credentials | None. A sandbox has no secret of the tenant, the deployment or the engine |
| Files | None from the host. A file enters through `CopyInAsync` and leaves through `CopyOutAsync`, each with a size limit, and both ends are the file store of section 15 |
| The code | Arrives as a file in the work folder, with the inputs as a JSON file beside it |
| The result | A program may define `main`. What it returns is serialised to a result file and returned as `SandboxExecution.Result`. This is Prism-RAG's convention, kept |

## 7. The container provider

*Revised 2026-12-23 (WP-6.2; implementation/STATUS.md, section 4):* a sandbox's volume is mounted at `/sandbox`, with the runner, the program and its inputs in `/sandbox/run` (root's, read-only to the program), the result in `/sandbox/result` and the work folder in `/sandbox/work`, the program's working directory; archives are written with the owners their entries name (the engine's `CopyUIDGID` would give every file to the container's user). Programs run by `exec` as `65534`; the container's own processes, an init that reaps what a program leaves and an idle process that keeps the container alive between executions, run as `65533`, an unprivileged user other than the programs', so that no program can trace or signal them. At the wall-clock limit, or when the caller cancels, the provider restarts the container, which stops every process of the program and keeps the work folder. Besides the hardening listed below, each container has a processor-time and a file-size limit (`ulimit`), and `nofile` 1024. Containers and volumes are labelled `prism.agents.sandbox` with their expiry (`MaxAge`, one hour by default), and are swept by it at start and every five minutes, never one the provider holds. Until sessions (WP-6.3) a sandbox is kept only until it is disposed of, and a network list is refused. The pool is kept per image, runtime, limits and language, for at most four such sets.

`PrismAI.Agents.Sandbox.Container` runs each sandbox through an OCI container engine, over the engine's API (SBX-12). It is extracted from Prism-RAG's container sandbox.

| Aspect | Design |
|---|---|
| Engine | Any engine that offers the Docker Engine API. On Windows and macOS the engine runs containers inside a Linux virtual machine; the provider supports those platforms for development (NFR-PRT-1) |
| Runtime | Chosen by `Prism:Agents:Sandbox:Container:Runtime`. Empty means the engine's default, for a developer's machine. `runsc` selects gVisor; a Kata runtime name selects Kata Containers. One provider and one image serve all three, so the step from a laptop to a multi-tenant deployment is a change of configuration |
| Runs as (SBX-8) | The unprivileged user `65534`, on a read-only root file system |
| Privileges | Every capability dropped, `no-new-privileges` set, the engine's default system-call filter kept |
| Image | Pinned by digest. A reference with a tag and no digest is refused, with `sandbox.image_not_pinned` |
| Writable places | The work folder, which is a fresh volume, and a temporary folder in memory, mounted `noexec` and `nosuid` |
| Network | None, unless section 5 applies |
| Logs | The engine keeps none of the container's output; the provider reads the streams itself |
| Clean-up | The container and its volume are removed when the sandbox is disposed of, and what an earlier process left behind is removed at start-up |

What Prism-RAG's provider already does is kept as it is: the user, the read-only root, the dropped capabilities, `no-new-privileges`, the memory, CPU and process limits, the in-memory temporary folder, the fresh volume, the cut of both output streams, and the warm pool. What is added: the choice of runtime, the reported isolation level, sessions with a reaper, the egress proxy, the disk and CPU-time limits, and the refusal of an unpinned image.

## 8. The remote provider and its protocol

*Revised 2026-12-24 (WP-6.5; implementation/STATUS.md, section 4):* as built in `PrismAI.Agents.Sandbox.Remote` and defined, with examples that the tests read, in [`products/Prism-Agents/docs/sandbox-protocol.md`](../../../products/Prism-Agents/docs/sandbox-protocol.md). Version 1.1 adds, beyond section 8.2, routes to open a session and say whether its sandbox is new (`POST {url}/sessions/{id}`, so that a sandbox's level is known before code runs), to end one (`DELETE {url}/sessions/{id}`) and to list its files (`GET {url}/sessions/{id}/files`); the answer of an execution names the image that ran, the limits reached (`limitsReached`) and the files of the work folder (`outputFiles`); a request may name its `minimumIsolation`; the limits carry `tempDiskBytes`, `fileBytes`, `executionFileBytes` and `executionFiles` beside the design's; the capabilities name `protocolVersions` and `maxIdleSeconds`; errors carry a `code`; and `Prism-Sandbox-Protocol: 1.1` names the version of a request and of its answer. Every addition is optional, as section 8.2 requires. The provider's connections are made by the outbound guard's clients, so an executor on a private address is listed in the guard's `AllowedHosts` and TLS is required unless the guard allows otherwise; authentication is mutual as TLS and the token make it: the provider verifies the executor's certificate, the executor the provider's bearer token from the secret provider; no client certificate is sent. The level an executor claims is reported at most at `Prism:Agents:Sandbox:Remote:TrustedIsolation`, shared kernel by default. Files are streamed with the file routes; where they travel inline, with an executor without them or of 1.0, they are held within the limits of one execution until the execution that carries them. `SandboxProviderDescriptor.Endpoint` names the executor's address for the audit record. The OpenAPI description of section 8.4 is not written; the document is the definition. *Revised 2026-12-24 (WP-9.4, findings R-16, R-18):* the provider's clients are of the purpose `sandbox:remote`, so an executor on a private address is listed in `Prism:Agents:Http:Outbound:AllowedHostsByPurpose:sandbox`, which `http_fetch` and a tenant's endpoints do not share, rather than in `AllowedHosts`; an `http` address needs `Prism:Agents:Sandbox:Remote:AllowPlainHttp`, which allows plain http to the executor's host alone while every other client of the guard needs TLS, and the start-up log names the connection.

`PrismAI.Agents.Sandbox.Remote` sends executions to executors on separate machines. It keeps untrusted code off the machines that hold tenant data and credentials, and lets Prism-Agents and Prism-RAG share executors (SBX-13).

### 8.1 The protocol as Prism-RAG defines it

| Route | Request | Answer |
|---|---|---|
| `POST {url}/execute` | `{ language, code, inputs, files: [{ name, content }], timeoutMs, memoryBytes, allowNetwork }`, where `content` is base64 | `{ exitCode, stdout, stderr, result, files, durationMs, timedOut }`. 400 with `{ error }` for a request it refuses. 401 without a valid token |
| `GET {url}/health` | — | `{ languages }` |

Members are in camel case. A bearer token is sent when one is configured. The protocol has no version, no statement of isolation, a network flag that is on or off, and two limits.

### 8.2 The extension

Version 1.1 adds what SBX-2 to SBX-6 need. Every addition is optional, so each side works with an older peer: an older executor ignores request members it does not know, and an older client ignores answer members it does not know.

| Addition | Form |
|---|---|
| A capabilities route | `GET {url}/capabilities` answers `{ protocolVersion, isolation, languages, imageDigest, sessions, fileStreams, network: { allowList }, limits: { timeoutMs, memoryBytes, cpuCount, cpuTimeMs, processes, diskBytes, outputBytes, fileBytes } }`. The limits are the most the executor will grant |
| Isolation | `isolation` is `shared-kernel`, `user-space-kernel` or `virtual-machine`: in the capabilities, and in each answer for the sandbox that ran |
| Limits | The request gains `limits: { cpuCount, cpuTimeMs, processes, diskBytes, outputBytes }` beside the existing `timeoutMs` and `memoryBytes`. The answer gains `limitsApplied` and `outputTruncated` |
| Network | The request gains `network: { mode, destinations }`, where `mode` is `none` or `allowList`. `allowNetwork` stays, and is false unless the mode is `allowList` |
| Sessions | The request gains `session: { id, idleSeconds }`. The id is derived from the tenant and the session by a hash, so an executor never learns either and can never join two tenants. The answer gains `sessionReset` |
| Files | Where `fileStreams` is true: `PUT {url}/sessions/{id}/files/{name}` and `GET` of the same, with a body that is the file. Otherwise files travel inline, as before |
| A refusal | 422 with `{ error, code, control }`, where `control` names what the executor cannot do |

### 8.3 What the client does

| Rule | Design |
|---|---|
| An executor that reports no isolation level | Is treated as shared kernel. That includes every executor that answers 404 to the capabilities route, which is every executor of protocol 1.0 |
| A request that needs a control the executor lacks | Is refused by the client, before anything is sent, with `sandbox.control_unavailable` and the control's name. The client does not rely on an executor to refuse what it does not understand |
| An executor of protocol 1.0 | Cannot apply the process, disk, CPU-time and output limits of section 4, and names no image. Every execution needs those limits (SBX-6), so the client refuses such an executor. A deployment that accepts the risk, and whose minimum is shared kernel, sets `Prism:Agents:Sandbox:Remote:AllowProtocol10`. An execution then runs under the two limits that 1.0 has, and its audit record says that the others, and the image, were not reported |
| One POST per execution | An execution is not safe to repeat, so the execute call is never retried. The health and capabilities calls are |
| Timeout | The client waits for the execution's wall-clock limit and a margin, then gives up |
| Transport | TLS, and a bearer token from the secret provider. An executor's address is the operator's configuration, not a tenant's |
| Files | Streamed where the executor offers it. Inline otherwise, encoded as the request is written, so that no file is held whole in memory (ART-3), within the executor's size cap |

### 8.4 Who owns the protocol

Open question 1 of the requirements asks which product owns the protocol's definition. The design position is that it moves to Prism-Agents with the sandbox, as the simplification plan moves the sandbox itself. The definition is published as a versioned document with an OpenAPI description. Prism-RAG's executor stays valid as it is, at protocol 1.0, and Prism-RAG adopts 1.1 when it takes its sandbox from Prism-Agents. ADR-012 records this as proposed.

*Revised 2026-12-30:* the last sentence but one no longer applies. Prism-RAG has no sandbox and no executor any more: both were deleted in its change into the context layer, which was decided before any release (its work package C3.6), and it takes neither from Prism-Agents. The protocol and the executor are Prism-Agents' alone (ADR-012, as revised).

## 9. The executor service

*Revised 2026-12-24 (WP-6.6; implementation/STATUS.md, section 4):* as built in `src/Prism.Agents.Sandbox.Executor` and `products/Prism-Agents/images/executor`. Its callers are named bearer tokens (`Prism:Agents:Sandbox:Executor:Callers`, each at least 32 characters, compared in constant time with every caller's); a caller's name is the tenant the container provider keeps its sandboxes for, and the session id of the protocol is the provider's session id, so that no caller reaches another's sessions. Sandboxes in use (an execution, or the opening of a session) are bounded by `MaxConcurrentSandboxes`, with a queue fair between callers (`MaxQueue`, `QueueTimeout`); a request that cannot have one is answered 429 with `Retry-After` before anything is created. A session unused for its idle limit is ended with its files by a reaper, and a sandbox of one execution is ended with it, also when its client goes away. `GET /healthz/live` and `GET /healthz/ready` (false while the engine cannot be reached) are served without a token; its metrics are on the meter `Prism.Agents.Sandbox.Executor`. Its image's bases are named by tag until a release pins them by digest; the image is built and pushed by no build of this work.

Version 1.0 ships an executor for the remote provider (SBX-17).

| Aspect | Design |
|---|---|
| What it is | A small ASP.NET Core application, `Prism.Agents.Sandbox.Executor`, published as a container image. It is an application, not a package that a host references |
| What it exposes | Protocol 1.1: the three routes of section 8 and the file routes |
| How it runs code | Through the container provider of section 7, against the engine on its own machine. Its isolation level is therefore that provider's probed level, and it reports it |
| What its machine holds | An engine, the sandbox image, and a token. No tenant data, no credential of a tenant, no route to the database |
| Concurrency | A limit on simultaneous sandboxes; a request beyond it is answered 429 with a time to retry |
| Authentication | The bearer token, compared in constant time. An executor with no token configured refuses to start outside development |
| In its place | A Prism-RAG executor that implements protocol 1.1 can be used in its place. Its executor of today speaks 1.0: it runs programs as child processes inside its own container, reports no isolation level and applies two limits. The client refuses it unless the deployment allows protocol 1.0 on purpose (section 8.3), and then only where the minimum is shared kernel |

## 10. The default image

*Revised 2026-12-24 (WP-6.7; implementation/STATUS.md, section 4):* as built in `images/sandbox` (the plan's `images/sandbox-python`): Python 3.13 and Node.js 22 (the binary alone) on `gcr.io/distroless/cc-debian13`, each base pinned by digest, with numpy, pandas, matplotlib, openpyxl, pypdf, python-docx and tabulate from wheels checked against their hashes; no shell, package manager, compiler or network tool. `build.ps1 sandbox-image` builds it reproducibly (two builds without the cache give one digest) and writes `image.lock.json`; `sandbox-image-scan` runs Trivy. Signing is deferred by the owner's decision of 2026-12-23, as for the packages. The image is pushed nowhere by the build; until a release publishes it, the provider's defaults stay Prism-RAG's stock images, and the release writes its digest into them.

| Aspect (SBX-16) | Design |
|---|---|
| Content | Python and Node.js on a slim base, a documented set of libraries for calculation, data analysis, plotting and document conversion, and the small runner that calls `main` and writes the result |
| The list | `images/sandbox/packages.md` in the repository names every library and its version. It is the documentation of the image and the input of its build |
| Build | In the release pipeline, for the processor architectures the release supports |
| Scan | For known vulnerabilities before each release. A finding of high or critical severity fails the release |
| Identity | Signed, with a bill of materials. The container provider's default configuration names the image by the digest of that release |
| Adding packages | A sandbox has no network by default, so nothing is installed at run time. An operator builds an image from the default one and configures its digest |

## 11. The code execution tool

*Revised 2026-12-24 (WP-6.8; implementation/STATUS.md, section 4):* as built, `execute_code` is added with `AgentBuilder.AddCodeExecution()` (or `AddTool(CodeExecution.CreateTool())`; `Prism.Agents.Sandbox.CodeExecution`), over the descriptor `RuntimeTools.ExecuteCodeDescriptor` of WP-2.9: state-changing, needing a sandbox, a timeout of three minutes. The policy evaluator recognises the tool by its type, so an agent that has it is refused at start unless a provider meets its policy. A call acquires through the session manager, saying that code ran in the session before when the session has files a program left or its history has a call of the tool; copies in, when the sandbox is new, the latest file of each name of the session, and the files the call names that are the run's or its session's (any other is refused and named); stores what the program left as files of the run, but a file the session stored, or the call copied in, with the same content. Its result is a JSON object (`status`, `exitCode`, `stdout` and `stderr` cut at 16 KiB each, `result`, `files` with their ids, `refusedFiles`, `limitsReached`, `sandboxReset` and its `notice`, `isolation`) with a note that the output is data, not instructions; the pipeline then delimits and bounds it. A refusal or a failure is a message the model reads, with the error's code and no host, path or credential. The run's events do not carry the level yet: a tool has no way to emit one; the result and the audit record do.

`execute_code` is the built-in tool through which an agent runs code (SBX-12).

| Argument | Meaning |
|---|---|
| `language` | `python` or `javascript` |
| `code` | The program |
| `files` | References to files of the run or the session to copy in |

| Step | What happens |
|---|---|
| 1 | The call passes the tool pipeline like any other. Its risk class is state-changing by default, so approval and guardrails can be written against it |
| 2 | The tool reads the sandbox policy in effect for the run's tenant: the minimum isolation, the limits and the network list |
| 3 | It acquires the sandbox of the tenant and the session. If the sandbox is new and the session has files, they are copied in |
| 4 | It copies in the files the call names, from the file store, and executes |
| 5 | It copies every file in the output folder to the file store, as files of the run |
| 6 | It returns the exit status, the two output streams, the result, the references of the output files, and whether the sandbox was reset. The result is limited like any tool result |
| 7 | The audit record of section 13 is written with the call's result |

## 12. Host tools called from code

When code inside a sandbox calls a tool of the host, the call passes the same policy, approval and audit as a call that the model makes directly (SBX-9).

| Aspect | Design |
|---|---|
| The contract | A provider that lets sandboxed code call host tools declares `SandboxCapabilities.HostToolCalls`, and routes every such call to `IToolCallPipeline.InvokeAsync` with the origin `Sandbox` ([06](06-tools-and-guardrails.md), section 11). It has no other way to a tool |
| Which tools | Only the agent's tools that are marked callable from code |
| A call that needs approval | Under the in-process host it can wait, within the execution's time limit. Under a durable host a run cannot park inside a program that is running, so the call is refused with `tool.approval_unavailable`, the program receives an error, and the model can make the call itself |
| Conformance | The sandbox suite has cases for a provider that declares the capability: a denied tool is denied, an audited call is audited, an undeclared tool is unreachable |
| Version 1.0 | Neither shipped provider declares the capability. Code in a sandbox cannot call a host tool in 1.0. The rule is met because there is no path that could break it, and the contract is in place for a provider that adds one. ADR-024 records the choice, and the question is listed for the owner |

## 13. Audit

*Revised 2026-12-24 (WP-6.8):* as built, the record is written through `IAuditWriter` after the execution, not in the transaction that records the call's result, for which the stores have no seam (as for management changes). Its details are `provider`, `endpoint` (a remote provider's), `isolation`, `imageDigest` (`unreported` for an executor of 1.0), `language`, `codeSha256`, `limits` (every limit in effect), `limitsReached`, `network`, `exitCode`, `durationMs`, `timedOut`, `sessionReset`, `stateLost`, `filesIn`, `filesOut`, `call` and `step`; the outcome is `succeeded`, `failed` (a program that failed or timed out, or a sandbox that failed) or `denied` (a refusal before anything ran, with its `error`).

Every execution is audited (SBX-10, SEC-7).

| Field of `sandbox.execution` | Content |
|---|---|
| Tenant, actor, run, time, outcome | As every audit record ([09](09-tenancy-security-and-audit.md), section 8) |
| Provider | The provider's id, and the executor's address for a remote one |
| Isolation level | As established for the sandbox that ran, not as configured |
| Image digest | Of the image that ran |
| Code | The SHA-256 of the program. The program itself is in the journal, as the tool call's arguments |
| Limits | The limits in effect, and any that was reached |
| Network | None, or the list |
| Exit status and duration | As returned |

The record is written in the transaction that records the tool call's result. Each execution also has a trace span and counts in the sandbox metrics ([11](11-observability-hosting-and-operations.md), sections 2 and 3).

## 14. Other ways to run code

| Option | Status | Note |
|---|---|---|
| Kubernetes pods with a runtime class | Could, a separate package (SBX-14) | The form that gVisor and Kata Containers take in a cluster |
| A managed session service | Could, a separate package | Strong isolation, tied to one cloud |
| Agent Framework's Hyperlight integration | Could, when it is stable | A preview today. Tool calls from its guest bypass function middleware, which is where the tool pipeline is attached; section 12's contract is what it would have to meet |
| A model provider's own code tool | Should (SBX-15) | Permitted or forbidden per tenant, forbidden by default, audited like a tool call ([05](05-model-gateway.md), section 10) |

Every further provider passes the suite of section 16, and is bound by sections 1 to 6.

## 15. Files and artifacts

Files that a run receives or produces are kept in a file store behind an interface (ART-1). Code execution passes files in and out through it, so it ships with the sandbox.

| Requirement | Design |
|---|---|
| ART-1: what a file records | Its tenant, the run that produced it, its session, its size, its media type and a SHA-256 checksum. `IFileStore.WriteAsync` computes the size and the checksum as it writes |
| ART-1: verified when read | `OpenReadAsync` returns a stream that hashes what passes through it. When the last byte has been read, a mismatch throws `FileIntegrityException`, code `file.corrupt`. A consumer that copies a file somewhere removes what it copied when that happens |
| ART-2: no service beyond PostgreSQL | The default store keeps content in `file_chunks`, 256 KiB a row ([02](02-domain-and-data-design.md), section 4.8). The in-memory store serves development |
| ART-2: object storage | An adapter is a separate package that implements `IFileStore` and passes its conformance suite. None is needed for version 1.0 |
| ART-3: streams | Writing reads the source a chunk at a time, and reading yields a chunk at a time. No file is held whole in memory, in the store or on the way to a sandbox |
| ART-3: limits | 64 MiB for a file and 256 MiB for the files of one run, under `Prism:Agents:Files`. A tenant's settings can lower them. A write that passes a limit is cut off and removed |
| ART-4: access | Reading or changing a file needs the tenant that owns it, and the permission that reading the run needs, `runs.read_content` |
| ART-4: retention and deletion | A file goes with its run: when the run's retention period passes, when the run or its session is deleted, and when the tenant is deleted (MEM-6, NFR-SEC-2) |
| Names | A file's name is a label. It never becomes a path on a host: the store keys content by the file's id, and a provider writes it into a sandbox under a name with every separator removed |
| Encryption | Chunks are encrypted like other content when a key provider is registered ([02](02-domain-and-data-design.md), section 9). The checksum is of the content before encryption |

*Revised 2026-12-23 (WP-6.4):* as built. `IFileStore` stays in `Prism.Agents.Storage`, where WP-1.3 put it; `FileIntegrityException` (`file.corrupt`), `FileLimits` and `FileAllowance` are in `Prism.Agents.Files`. The limits are `Prism:Agents:Files` (`MaxFileBytes`, `MaxRunBytes`, `MaxTenantBytes`, unset by default, and `AllowedMediaTypes`, exact or `type/*`, every type when empty), applied by the store itself, in memory and on PostgreSQL: the media type before a byte is read (`file.media_type_not_allowed`), the size while the write streams, so that a write is cut off at the first chunk past the least of the file's limit and what remains of its run's and its tenant's (`file.limit_exceeded`), counting files still being written. A write that fails, is cancelled or passes a limit removes what it wrote. The chunks a file has follow from its size, so a missing chunk is found wherever it was; a chunk whose authentication fails is reported as `file.corrupt` too, and every message names the file and not its content. A tenant's settings do not lower the limits yet, and the permission `runs.read_content` is not checked yet: the store gives a tenant's files to that tenant alone, and the permission is WP-3.6's (STATUS.md, section 4). No source project but a sandbox provider writes to the host's file system (`FileStoreRuleTests`).

## 16. Conformance, and what is extracted

`TCK-SANDBOX` is an abstract suite in `PrismAI.Agents.Conformance`. Each provider passes it with each runtime it supports, and the remote provider passes it against the executor of section 9 (EXT-7; release criterion 6).

| Group | Cases |
|---|---|
| Carried over from Prism-RAG's kit of 12 | Descriptor and health; standard output; a result from inputs; a failing program is a result, not an exception; the time limit; the output limit; the memory limit; files in and out; nothing is left from one execution to the next where no session is asked for; the network is closed; cancellation; an unknown language is refused |
| Added | The level a provider reports is the level of the runtime in use, and a sandbox below the minimum is refused. A session's sandbox is kept and is given to no other session or tenant. A sandbox is destroyed at its idle limit, with its files. The process, disk and CPU-time limits hold. A network list admits its destinations and nothing else. No variable or file of the host is visible. An unpinned image is refused. The audit record has every field of section 13. A pool never hands out a sandbox that has run code |
| The escape set | From Prism-RAG's security tests: host files and the engine's socket, outbound network and name resolution, internal and metadata addresses, a fork bomb, a memory bomb, an endless loop, an output flood, and the calls that leave a container when they are allowed |

`TCK-EXECUTOR` is the same idea for the other side of the protocol: it drives an executor over HTTP and checks protocol 1.0, and 1.1 where the executor claims it. Prism-RAG's executor can be held to it.

| Part | In Prism-RAG | In Prism-Agents |
|---|---|---|
| The port | `ICodeSandbox`: one execution | `ISandboxProvider` and `ISandbox`: sessions, levels, limits, a network policy |
| The container provider | `ContainerSandbox`, on the Docker Engine API, hardened | Moves, with the additions of section 7 |
| The remote provider | `RemoteSandbox` and its three records | Moves, and speaks 1.1 |
| The executor | A host that runs programs as child processes | Rewritten, as an application over the container provider: child processes of one container cannot give each tenant and session a sandbox of its own, at a level that is reported. Prism-RAG's remains usable as a 1.0 peer where a deployment allows it |
| The image | Two stock images, pinned by digest | One image that the project builds, scans and signs |
| Choosing a provider | From Prism-RAG's settings and plugin registry | Rewritten: .NET configuration and tenant policy |
| Sessions, isolation levels, a network list, the audit of an execution | None | New |
| The kit and the escape tests | `TCK-SANDBOX`, 12 cases; `SandboxEscapeTests` | Move and grow |
| Files | Prism-RAG's blob store, by key | `IFileStore`, new, with a PostgreSQL default |
