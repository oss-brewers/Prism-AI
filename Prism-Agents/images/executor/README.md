# The executor service image

The executor service (`src/Prism.Agents.Sandbox.Executor`; [design 10, section 9](../../../design/Prism-Agents/design/10-sandbox-and-files.md)) serves the [remote sandbox protocol 1.1](../../docs/sandbox-protocol.md) and runs every request through the container provider on its own machine. This folder holds its image definition and the deployment that isolates it. The image is built by `docker build -f images/executor/Dockerfile .` from the root of Prism-Agents, and is pushed nowhere by that build.

## What the image holds

| Item | What |
|---|---|
| Base | ASP.NET Core's chiseled runtime image: no shell, no package manager, a non-root user (`app`) |
| Application | The executor, published in Release, with the container provider it runs code through |
| Not in it | No tenant data, no credential of the runtime, no connection string, no sandbox image (the engine pulls that by digest) |

The bases are named by tag until a release pins them by digest, as `images/sandbox/image.lock.json` pins the sandbox image's; the release's scan and bill of materials cover this image with WP-9.6.

## The deployment that isolates it

| Rule | How |
|---|---|
| A machine of its own | The executor runs on machines apart from the runtime's: untrusted code never runs where tenant data and credentials are (SBX-13) |
| One privileged dependency | The container engine's socket, mounted read-write at the engine's path (`/var/run/docker.sock`, or Podman's socket with `Prism:Agents:Sandbox:Container:Endpoint`), with the socket's group added to the container (`--group-add <gid>`). Nothing else of the host is mounted. A socket proxy that allows only the container, exec, archive, volume and network calls the provider makes narrows it further |
| The executor's own container | Read-only root file system, every capability dropped, `no-new-privileges`, the base's non-root user |
| Network | Reachable from the runtime's hosts alone, on its TLS port. No route to the runtime's database or to any service of the deployment. With `AllowNetwork`, the provider's egress network is the only one with a route out |
| TLS | Kestrel's certificate, such as `Kestrel__Certificates__Default__Path` and its key from a mounted secret: the runtime's provider verifies it, as the executor verifies the runtime's token |
| Callers | `Prism__Agents__Sandbox__Executor__Callers__0__Name` and `…__Token` (32 characters or more) from the platform's secret store, one per runtime deployment. Outside the `Development` environment the executor refuses to start without one |
| Sandboxes | The container provider's settings under `Prism__Agents__Sandbox__Container__…`: the runtime (`runsc` for gVisor), the images by digest, the pool; the capacity under `Prism__Agents__Sandbox__Executor__MaxConcurrentSandboxes` |
| Health | `GET /healthz/live` and `GET /healthz/ready` (ready is false while the engine cannot be reached), without a token |

## On the runtime's side

```json
{
  "Prism": {
    "Agents": {
      "Sandbox": {
        "Provider": "remote",
        "Remote": { "Url": "https://executor.internal:8443/", "TokenSecret": "sandbox-executor-token", "TrustedIsolation": "UserSpaceKernel" }
      },
      "Http": { "Outbound": { "AllowedHosts": [ "executor.internal" ] } }
    }
  }
}
```

The executor's address is on the outbound guard's `AllowedHosts`, since it is usually a private address; the token is the deployment's secret `sandbox-executor-token`; `TrustedIsolation` is the level the operator trusts this executor to give, which caps the level it reports.
