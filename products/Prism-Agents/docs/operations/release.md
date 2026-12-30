# Releasing Prism-Agents

This page is the procedure for making a release of Prism-Agents: its packages, its two images and their evidence (WP-9.6; design 13,
section 12). A release is built by the pipeline from a tag `agents-v<version>`; the only manual step after the tag is the owner's approval to
publish. Everything the pipeline runs is a target of `build.ps1`, so each step can be run, and checked, on a developer's machine first.

> **No release has been made** (2026-12-30). The source carries version 1.0.0, and the repository has a tag `v1.0.0` for the whole suite;
> both name the version being prepared, and neither is a release. This procedure has been run on a developer's machine only, as
> `1.0.0-rc.1` on 2026-12-24; nothing was published.

## What a release produces

| Artefact | What | Made by |
|---|---|---|
| Packages | Every packable project of `src/` but the previews of `build/dependency-rules.json` (the A2A package is a preview, versioned apart), each with its symbol package, Source Link, a generated README, `LICENSE`, `NOTICE` and `THIRD-PARTY-NOTICES.txt`; the command-line tool as a .NET tool. Byte-identical in two packs | `build.ps1 pack`, `release` |
| The package check | `build/release/package-check.md`: the content of each package; throw-away consumers restored from the packages' folder alone; the tool installed and run; the licence allow-list, the notices and the vulnerability scan on the graph a consumer gets | `build.ps1 package-check` |
| Package validation | `EnablePackageValidation` on every pack; once a release is published, the previous release is the baseline of each package it shipped | `Directory.Build.props`, `build.ps1 pack` |
| Bills of materials | CycloneDX 1.7 for each package (`build/release/bom/`) and for each image (`build/release/images/<image>.cdx.json`, Trivy's CycloneDX) | `build.ps1 bom`, `release-images` |
| Images | `prism-agents-sandbox` (images/sandbox) and `prism-agents-executor` (images/executor), each one index of linux/amd64 and linux/arm64, as an OCI archive (`build/release/images/<image>.oci.tar`) recorded with its digests in `build/release/images.json` | `build.ps1 release-images` |
| Release notes | `build/release/release-notes.md`, from `build/release/release-notes-template.md`: the release's own words, the packages and images with their digests, the signatures' state, the work packages and the deviations of `STATUS.md` | `build.ps1 release-notes` |
| Provenance | `build/release/provenance.intoto.json` (unsigned, every artefact with its SHA-256); in the pipeline, a signed attestation of the packages and archives, and of each image as published | `build.ps1 release`, the release and publish jobs |

Signing is deferred by the owner's decision of 2026-12-23. `build.ps1 signatures` reports every unsigned package and image, and the publish
job runs it with `-RequireSignatures`, so nothing unsigned can be published: until signing exists, the publish job stops at that step.

## The release commit

On the commit that will be tagged, in this order:

1. **The prerequisites.** `Directory.Packages.props` and `Directory.Build.props` pin Prism Gateway, Prism AI Workflow and Prism-RAG's client
   at released versions (a stable package cannot depend on a pre-release: the pack fails with NU5104). `build.ps1 release-check` (WP-9.7)
   checks the rest.
2. **The notices.** `./build.ps1 licences` regenerates `THIRD-PARTY-NOTICES.txt`; commit it if it changed.
3. **The public API.** For a stable version, `./build.ps1 api-ship` moves `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt` in every
   package of the release; build and review the result. A pre-release may keep entries unshipped.
4. **The sandbox image in the provider's defaults.** `./build.ps1 release-images -Version <version> -Registry <registry>` builds both images
   for both platforms and records the sandbox image's index digest in `images/sandbox/image.lock.json`; then
   `./build.ps1 sandbox-image-defaults -Registry <registry> -Version <version>` writes `<registry>/prism-agents-sandbox@<index>` into
   `ContainerSandboxOptions.DefaultPythonImage` and `DefaultJavaScriptImage`, static read-only fields whose value is not in the public API, so
   a new digest after a release is no API change. The image is reproducible, so the
   pipeline builds the same index from the tag; a stable release fails without this step, and the publish job checks it again against what
   the registry received. `-DryRun` writes a copy and leaves the source as it is. Commit the source file with the lock, which now
   records the index.
5. **The release's own words.** Write `build/release/notes/<version>.md` (the highlights, breaking changes and upgrade notes in prose);
   the release notes take it as their highlights.
6. **A local run.** `./build.ps1 release -Version <version> -Images -Registry <registry>` runs everything the release job runs. It warns
   when the working tree has uncommitted changes, since packages built from it are not reproducible from a tag.

Commit, then tag `agents-v<version>` and push the tag. The version must be a semantic version above the previous release tag; a public
member that the previous release shipped and that is gone needs a new major version (a minor one below 1.0).

## What the pipeline does with the tag

| Job | What |
|---|---|
| Everything nightly runs | The gates, the platform and framework matrices, the integration, sandbox and durability tiers; `sandbox-image` and `executor-image` build each image for both platforms twice, the second time without the cache, and scan it |
| `release` | `build.ps1 release -Version <version> -Images -Registry <registry>`, `release-check`, the signing placeholder, the provenance attestation, and the evidence uploaded as the artefact `agents-release-<version>` |
| `publish` | Only when the repository variable `PRISM_AGENTS_PUBLISH` is `true`, in the environment `prism-agents-release` whose approval is the owner's. `signatures -RequireSignatures` (packages and images); `publish-images` (the provider's defaults checked against the sandbox image's reference, each archive pushed with `skopeo copy --all --preserve-digests` and the digest the registry received compared with the index that was built); a provenance attestation of each image; then the packages pushed to nuget.org |

The registry is the repository variable `PRISM_AGENTS_IMAGE_REGISTRY`, by default `ghcr.io/<owner>`; the publish job logs in with the secret
`PRISM_AGENTS_REGISTRY_TOKEN` (and the variable `PRISM_AGENTS_REGISTRY_USER`), or the job's own token for the GitHub registry. The feed's key
is the environment's secret `NUGET_API_KEY`.

## Checking a release without publishing it

| Command | What it checks | Needs |
|---|---|---|
| `./build.ps1 release -Version 1.0.0-rc.1` | The packages end to end | .NET SDK, the network for nuget.org |
| `./build.ps1 release -Version 1.0.0-rc.1 -Images` | The images too (built, verified, archived, scanned, their bills of materials) | A container engine with BuildKit and the containerd image store; an emulator for the sandbox's linux/arm64 |
| `./build.ps1 sandbox-image-defaults -Registry <registry> -DryRun` | The step that names the sandbox image in the defaults, on a copy | `release-images` run first |
| `./build.ps1 publish-images -Registry <registry> -Version <version> -DryRun` | Each archive against `images.json`, the defaults against the sandbox image's reference, and the pushes that would be made; nothing is pushed | `release-images` run first |
| `./build.ps1 signatures` | Reports the unsigned packages and images; with `-RequireSignatures`, fails on them, as publishing does | `pack` or `release` run first |
| `./build.ps1 release-check` | Every release criterion a script can check, written to `build/release/release-report.md`: each test class the traceability matrix names exists; each Must traces to work packages that `STATUS.md` marks done; each test a Must names passed in the candidate's results and no test was skipped; each gate, pipeline, review or external verification of a Must has its record in `build/release/records`; Prism Gateway, Prism AI Workflow and the Prism-RAG client are released versions from the public feed; the matrix, `STATUS.md`, the documentation's links, the licence and the notices | The test targets run first: each writes its results as TRX to `TestResults/candidate` (or name a folder with `-Results`); the plan in `design/Prism-Agents` |
| `./build.ps1 gate-tests` | The release scripts' own tests (`build/tests/Release.Tests.ps1`, `PackageContent.Tests.ps1`, `Images.Tests.ps1`, `ReleaseCheck.Tests.ps1`) | Pester 3.4 |

A record of `build/release/records` is a Markdown file that names the requirement it stands for and carries the line `Result: passed` (a
gate or a pipeline job, with the run it came from) or `Signed: <who>, <date>` (a review or an external test, signed by the person who did it).

## Moving a pin

| Pin | Where | How |
|---|---|---|
| The images' bases | `ARG <NAME>_IMAGE=<name:tag>@sha256:<index>` in each Dockerfile | Take the index digest of the new tag (`docker buildx imagetools inspect <name:tag>`), then `build.ps1 sandbox-image -Verify` or `executor-image -Verify`, the scan, and commit the Dockerfile with the image's new `image.lock.json` |
| gVisor in the pipeline | `GVISOR_RELEASE` and `GVISOR_SHA512_X86_64`, `GVISOR_SHA512_AARCH64` of the job `sandbox-runtimes` | A dated release (`yyyymmdd.n`) of `https://storage.googleapis.com/gvisor/releases/release/`: each architecture's `gvisor.tar.bz2.sha512`, checked against a download of the archive |
| The scanner | `$script:Trivy` in `build/scripts/Images.psm1` | Its index digest, as for a base |
| A scan's exception | `images/<image>/vulnerability-exceptions.txt` | One line: the finding, an expiry, the reason; it lapses at its expiry |
