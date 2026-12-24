# The reference host's image

The image of [the reference host](../../hosts/Prism.Agents.Host/README.md), with the `prism-agents` tool and the operator console, which [deploy/](../../deploy/README.md) runs. It is built by `./build.ps1 host-image` (or `./deploy/publish-image.ps1`, or by hand from the root of Prism-Agents: `docker buildx build -f images/host/Dockerfile --build-context suite=.. .`), and pushed nowhere by either unless `publish-image.ps1 -Push` is given.

## What the image holds

| Item | What |
|---|---|
| Base | ASP.NET Core's chiseled runtime image (`aspnet:11.0.1-resolute-chiseled`, pinned by the digest of its index): no shell, no package manager, a non-root user (`app`) |
| Host | `hosts/Prism.Agents.Host`, published in Release once, on the builder's platform, as portable IL with no apphost (`sdk:11.0.101-resolute`, pinned by digest), in `/app` |
| Tool | `prism-agents` (`src/Prism.Agents.Cli`) in `/app/cli`, run with the host's runtime configuration so that the host's composition, loaded with `--host`, finds ASP.NET Core: `dotnet exec --runtimeconfig /app/Prism.Agents.Host.runtimeconfig.json /app/cli/Prism.Agents.Cli.dll <command>`. `PRISM_AGENTS_HOST` names the host's assembly |
| Console | `src/Prism.Agents.WebUI.Operator`, built with `/console/` as its base (`node:22-slim`, pinned by digest), in `/app/wwwroot/console`, with its own notices |
| Licences | `LICENSE`, `NOTICE` and `THIRD-PARTY-NOTICES.txt` in `/usr/share/licenses/prism-agents/` |
| Health | `HEALTHCHECK` runs `dotnet /app/Prism.Agents.Host.dll probe`, which asks `/health/ready` |
| Not in it | No connection string, no provider key, no signing key, no tenant data. `Dockerfile.dockerignore` keeps build output, installed packages, tests, samples and `deploy/` out of the context |

## Build and scan

| Step | How |
|---|---|
| Build | `./build.ps1 host-image [-Platforms linux/amd64,linux/arm64] [-Verify]`: bases by digest, the commit's time as `SOURCE_DATE_EPOCH`, rewritten timestamps; then started in `Development` with the offline model, read-only and with every capability dropped, until `/health/live` and `/console/` (with its content security policy) answer. The digests, bases, commit and .NET runtimes go to `image.lock.json`. It needs Prism Gateway's and Prism AI Workflow's packages in `build/local-feed` (`./build.ps1 gateway-feed`, `workflow-feed`) |
| Scan | `./build.ps1 host-image-scan`: Trivy pinned by digest; a finding of high or critical severity fails unless `vulnerability-exceptions.txt` here accepts it until an expiry |
| Release | Not part of `release-images`: the host is a reference, not a release artefact of version 1.0 (STATUS.md, section 4) |
