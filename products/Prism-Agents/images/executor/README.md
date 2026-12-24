# The executor service image

The executor service (`src/Prism.Agents.Sandbox.Executor`; [design 10, section 9](../../../../design/Prism-Agents/design/10-sandbox-and-files.md)) serves the [remote sandbox protocol 1.1](../../docs/sandbox-protocol.md) and runs every request through the container provider on its own machine. This folder holds its image definition and the deployment that isolates it. The image is built by `./build.ps1 executor-image` (or by hand, from the root of Prism-Agents, `docker buildx build -f images/executor/Dockerfile --build-context suite=.. .`), and is pushed nowhere by that build.

## What the image holds

| Item | What |
|---|---|
| Base | ASP.NET Core's chiseled runtime image (`aspnet:11.0.1-resolute-chiseled`, pinned by the digest of its index): no shell, no package manager, a non-root user (`app`) |
| Application | The executor, published in Release once, on the builder's platform, as portable IL with no apphost (`sdk:11.0.101-resolute`, pinned by digest), with the container provider it runs code through; the same bytes in the linux/amd64 and linux/arm64 images |
| Licences | `LICENSE`, `NOTICE` and `THIRD-PARTY-NOTICES.txt` in `/usr/share/licenses/prism-agents/` |
| Not in it | No tenant data, no credential of the runtime, no connection string, no sandbox image (the engine pulls that by digest) |

## Build, scan and release

| Step | How |
|---|---|
| Build | `./build.ps1 executor-image [-Platforms linux/amd64,linux/arm64] [-Verify]`: reproducible (bases by digest, a deterministic publish, the commit's time as `SOURCE_DATE_EPOCH`, rewritten timestamps; `-Verify` builds each platform again without the cache and compares the digests), then started as the deployment runs it (read-only root, no capability, no new privileges) until `/healthz/live` answers. The digests, the bases, the commit and the .NET runtimes go to [`image.lock.json`](image.lock.json); they change with every commit of the executor's source |
| Scan | `./build.ps1 executor-image-scan`: Trivy pinned by digest; a finding of high or critical severity fails unless [`vulnerability-exceptions.txt`](vulnerability-exceptions.txt) accepts it until an expiry |
| Release | `./build.ps1 release-images` builds it from the tag with the release's version and commit, exports one index of both platforms as an OCI archive, scans it and writes its CycloneDX bill of materials; the publish job pushes it as `<registry>/prism-agents-executor:<version>` with its digests kept ([the release procedure](../../docs/operations/release.md)). Signing is deferred by the owner's decision of 2026-12-23 |

## The deployment that isolates it

| Rule | How |
|---|---|
| A machine of its own | The executor runs on machines apart from the runtime's: untrusted code never runs where tenant data and credentials are (SBX-13) |
| One privileged dependency | The container engine's socket, mounted read-write at the engine's path (`/var/run/docker.sock`, or Podman's socket with `Prism:Agents:Sandbox:Container:Endpoint`), with the socket's group added to the container (`--group-add <gid>`). Nothing else of the host is mounted. A socket proxy that allows only the container, exec, archive, volume and network calls the provider makes narrows it further |
| The executor's own container | Read-only root file system, every capability dropped, `no-new-privileges`, the base's non-root user |
| Network | Reachable from the runtime's hosts alone, on its TLS port. No route to the runtime's database or to any service of the deployment. With `AllowNetwork`, the provider's egress network is the only one with a route out |
| TLS | Kestrel's certificate, such as `Kestrel__Certificates__Default__Path` and its key from a mounted secret: the runtime's provider verifies it, as the executor verifies the runtime's token |
| Callers | `Prism__Agents__Sandbox__Executor__Callers__0__Name` and `…__Token` (32 characters or more) from the platform's secret store, one per runtime deployment. Outside the `Development` environment the executor refuses to start without one |
| Sandboxes | The container provider's settings under `Prism__Agents__Sandbox__Container__…`: the runtime (`runsc` for gVisor), the images by digest, the pool, the sandboxes kept in all and for each caller (`MaxSandboxes`, `MaxSandboxesPerTenant`), a volume sized to the work folder on an XFS data root with project quotas (`SizedWorkVolume`); the capacity under `Prism__Agents__Sandbox__Executor__MaxConcurrentSandboxes` |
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
