# Sandbox setup

Agents that run code — the code interpreter tool, a data-analysis step — run it in a sandbox, never in the host's process. This page is for
the operator who provides the sandboxes. How an agent uses them is [code execution](../guides/code-execution.md); what each isolation level
stops, and what it cannot, is [the isolation levels](../security/sandbox-isolation-levels.md).

## Choose a provider

| Provider | Package | Runs code | Use it when |
|---|---|---|---|
| Container (`container`) | `PrismAI.Agents.Sandbox.Container` | In containers on a container engine the host reaches: Docker or Podman, on Linux, or Docker Desktop for development | One trust zone: the host's machine may run untrusted code, or the engine is on a machine of its own reached over its socket |
| Remote (`remote`) | `PrismAI.Agents.Sandbox.Remote` | On a sandbox executor service on other machines, over HTTPS | Untrusted code must never run where tenant data and credentials are. The recommended production shape |

`Prism:Agents:Sandbox:Provider` names the provider to use; when it is empty, the first registered provider that runs the language and reaches
the minimum level is used. Without a provider, an agent that needs code execution is refused when it is built.

## The isolation level

Each sandbox reports the level it actually runs at, measured by a probe, not taken from a setting:

| Level | Runtime | Default minimum for |
|---|---|---|
| `SharedKernel` | The engine's default runtime (runc) | A single-tenant host |
| `UserSpaceKernel` | gVisor (`runsc`) | A multi-tenant host |
| `VirtualMachine` | Kata Containers | — |

`Prism:Agents:Sandbox:MinimumIsolation` sets the deployment's minimum; a tenant's settings or an agent may raise it, never lower it. A
provider that cannot establish the minimum, or a probe that fails or does not answer, runs no code: the call fails with
`sandbox.isolation_too_low` or `sandbox.unavailable`, and the health check `prism-agents-sandbox` reports degraded. A multi-tenant
deployment that lowers the minimum to the shared kernel on purpose is warned of it at every start.

Check what a machine gives before you rely on it:

```text
prism-agents sandbox probe --host ./MyHost.dll --config appsettings.Production.json
```

## The container provider

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#container-sandbox -->
```csharp
services.AddPrismAgents(configuration, o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel)
    .AddContainerSandbox(configuration, o => o.Runtime = "runsc");   // gVisor
```

Its settings are under `Prism:Agents:Sandbox:Container` ([the configuration reference](configuration.md#prismagentssandboxcontainer)):

- **The engine.** `Endpoint` is the engine's API, such as `unix:///run/podman/podman.sock`; the platform's default socket or pipe when empty.
  Access to the engine's socket is access to the machine: give it to the host's process alone.
- **The runtime.** `Runtime` is the OCI runtime each container is created with: empty for the engine's default (shared kernel), `runsc`
  for gVisor, a Kata runtime for a virtual machine. Install and register the runtime with the engine first; Docker Desktop offers no `runsc`.
- **The images.** `PythonImage` and `JavaScriptImage` must be pinned by digest (`name@sha256:…`); a tag alone is refused with
  `sandbox.image_not_pinned`. The defaults are pinned. A release also publishes the project's own image, `prism-agents-sandbox`, with Python
  3.13, Node.js 22 and common data libraries, and no shell, package manager, compiler or network tool
  ([what it holds](../../images/sandbox/packages.md)). To add libraries, build your own image from it and pin your digest.
- **Capacity.** `MaxSandboxes` (32) and `MaxSandboxesPerTenant` (8) bound the sandboxes the provider keeps; `WarmPool` keeps created
  containers ready to cut the start time; `MaxAge` and `SweepInterval` remove what a process that died left behind.
- **Disk.** Without `SizedWorkVolume`, the work folder is held by per-process file limits and a watch every 15 seconds; with it, each
  sandbox's volume has the work folder's size, which needs an XFS data root mounted with project quotas.
- **The deployment's own endpoints.** `DeploymentEndpoints` lists hosts no sandbox may reach whatever a network list allows; the PostgreSQL
  stores' hosts and the engine's address are added for you, and private, loopback and link-local addresses are refused anyway.

Each sandbox runs as an unprivileged user with every capability dropped, `no-new-privileges`, a read-only root and the engine's system-call
filter (or the stricter one in `SeccompProfile`), and is held by the limits of `Prism:Agents:Sandbox:Limits`: processors, processor time,
memory, processes, disk, output, wall-clock time and file sizes. A tenant or an agent may lower the limits.

## The remote provider and the executor service

The executor service runs on machines of its own and serves the [remote sandbox protocol](../sandbox-protocol.md); it runs each request
through the container provider on its machine. Deploy its image, `prism-agents-executor`, as [its README](../../images/executor/README.md)
describes: a machine apart from the runtime's, the engine's socket as its one privileged dependency, a read-only root, TLS with Kestrel's
certificate, and one caller token (32 characters or more) per runtime deployment under `Prism:Agents:Sandbox:Executor:Callers`. Its own
settings — capacity, queue, idle time, whether sandboxes may have a network — are under `Prism:Agents:Sandbox:Executor`, and its health is
`/healthz/live` and `/healthz/ready`.

On the runtime's side:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#remote-sandbox -->
```csharp
services.AddPrismAgents(configuration)
    .AddRemoteSandbox(configuration);   // Prism:Agents:Sandbox:Remote: Url, TokenSecret, TrustedIsolation
```

```json
{
  "Prism": {
    "Agents": {
      "Sandbox": {
        "Provider": "remote",
        "MinimumIsolation": "UserSpaceKernel",
        "Remote": { "Url": "https://executor.internal:8443/", "TokenSecret": "sandbox-executor-token", "TrustedIsolation": "UserSpaceKernel" }
      },
      "Http": { "Outbound": { "AllowedHostsByPurpose": { "sandbox": [ "executor.internal" ] } } }
    }
  }
}
```

- `TokenSecret` is a secret reference, resolved through the host's secret provider; the value is the executor's caller token.
- The executor's address is usually private, so the outbound guard must allow it, for the sandbox client alone (`AllowedHostsByPurpose`).
- `TrustedIsolation` is the level you trust this executor to give; it caps the level the executor reports.
- The executor must be reached over `https`. `AllowPlainHttp` allows plain `http` to the executor's own host, for a test bench only, and the
  start-up log names the connection.

## Network for sandboxes

A sandbox has no network by default. To let code reach a service, list it in `Prism:Agents:Sandbox:AllowedDestinations` as `host:port`; a
tenant's settings may then allow some of those destinations for its agents. Traffic goes through a proxy that connects only to the listed
names and refuses private addresses, the metadata service and the deployment's own endpoints. Read the known limits of that proxy in
[the isolation levels](../security/sandbox-isolation-levels.md#known-residual-risks-at-every-level) before you allow a destination that
serves many sites.

## Checking a sandbox

The conformance kit's sandbox suite and escape set run against a real engine; the results of each platform are in
[the conformance and platform matrix](../conformance/matrix.md). After a change of engine, runtime or image, run `prism-agents sandbox probe`,
and watch `prism.agents.sandbox.executions` by outcome ([telemetry](telemetry.md), [the runbook](runbook.md#sandbox-executions-fail)).
