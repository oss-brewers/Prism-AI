# Images

**Level:** Intermediate → Advanced · **Status:** Available — built locally by `./build.ps1 images` for x64 and arm64 with their bills of materials and scan; publishing them to a registry under one multi-architecture tag, signed, arrives with release 1.0 (C7.6), and the names of L11 (`prism-rag`, `prism-rag-parser`, `prism-rag-migrator`) with C7.3

## In short

A release has four images, all built from this repository and all running as the non-root user 1654 with a read-only root filesystem. `./build.ps1 images` builds them into the local Docker for one or both architectures, writes a software bill of materials for each, and scans it for known vulnerabilities. Nothing is pushed anywhere by the build.

## The images

| Image | From | Runs |
|---|---|---|
| `prismrag/api` | `src/Hosts/PrismRag.Api` | The API, the MCP server and health on 8080 (no web client: the experience is Prism AI Studio's); can host every role (Minimal profile) |
| `prismrag/worker` | `src/Hosts/PrismRag.Worker`, with the parser host's native libraries | The background roles; health on 8080 |
| `prismrag/migrator` | `src/Hosts/PrismRag.Migrator` | Applies the schema and exits; with `--wait <seconds>`, waits for it instead (a Kubernetes init container) |
| `prismrag/cli` | `src/Hosts/PrismRag.Cli` | Administration and one-off jobs, such as installing the layout model pack |

They are built with the .NET SDK's container support, without a Dockerfile, on the chiselled ASP.NET runtime, in its `-extra` variant, which carries the ICU culture data the translated texts need. The base is pinned by the digest of its multi-platform index, so each architecture takes its own image of the same release. Because the chiselled base has no shell or HTTP client, each host checks its own health with `--healthcheck`.

## Building them

```powershell
./build.ps1 images                                            # every image, for this machine's default platform (linux-x64)
./build.ps1 images -Project worker                            # one image
$env:PRISM_RAG_IMAGE_PLATFORMS = 'linux-x64,linux-arm64'; ./build.ps1 images   # both architectures
```

| Tag | Which image |
|---|---|
| `prismrag/<image>:<version>` | The first platform built: what the Compose files and the Kubernetes manifests run |
| `prismrag/<image>:<version>-amd64`, `…-arm64` | Each platform's image. A registry joins them under one tag when a release is published |

The machine's engine runs the other architecture's image under emulation, which `ImageTests` uses to start both.

## Bills of materials and the scan

For each image and architecture the build writes, with tools pinned in `build/tools.json`:

| File | Content |
|---|---|
| `artifacts/images/sbom/<image>-<version>-<arch>.spdx.json` | The software bill of materials (SPDX 2.3), by syft: the application's assemblies and packages, and the base image's |
| `artifacts/images/scan/<image>-<version>-<arch>.json` | Trivy's report of the known vulnerabilities in the image, read from the image itself so that the distribution's packages are covered as well as the application's |

`ImageTests` scans each image again with the current vulnerability database and fails when it has a high or critical finding, and `./build.ps1 scan` keeps the gate on the packages themselves.

## Related

- [Security hardening](../operate/security-hardening.md)
- Low-level design [L11, section 7 (deployment)](../../../design/low-level-design/L11-hosting-and-operations.md)
