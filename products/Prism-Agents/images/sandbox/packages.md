# The default sandbox image

The image the container provider runs code in (WP-6.7; design 10, section 10; SBX-16). This file is its documentation and the input of its
build: it says what the image holds, where each part comes from, and how it is built, scanned and identified. The exact digests of a build are
in [`image.lock.json`](image.lock.json), which `build.ps1 sandbox-image` writes.

## What it holds

| Part | Version | From | Why |
|---|---|---|---|
| Base | Debian 13 (trixie), distroless `cc` | `gcr.io/distroless/cc-debian13`, pinned by digest | The C library, the C++ runtime, OpenSSL and the CA certificates; no shell, no package manager, no tool |
| Python | 3.13 (3.13.18 at this pin) | `/usr/local` of `python:3.13-slim`, pinned by digest | The interpreter of `python` programs, of the runner, of the usage command and of the egress proxy |
| Node.js | 22 (22.23.5 at this pin) | `/usr/local/bin/node` of `node:22-slim`, pinned by digest; the binary alone, without npm or corepack | The interpreter of `javascript` programs |
| Shared libraries | as the Python image's Debian has them | The Python image, only those an interpreter or an extension loads and the base lacks | Found by `ldd` in the build, at their real paths |

### The Python libraries

Pinned in [`requirements.in`](requirements.in); every distribution they need, with the SHA-256 of its wheel for x86-64 and for arm64, is in
[`requirements.txt`](requirements.txt), which [`lock-requirements.py`](lock-requirements.py) makes. The build installs wheels only, each
checked against its hash (`pip install --require-hashes --only-binary=:all:`), then removes pip.

| Library | Version | For | Licence |
|---|---|---|---|
| numpy | 2.3.5 | Calculation | BSD-3-Clause |
| pandas | 2.3.3 | Data analysis | BSD-3-Clause |
| matplotlib | 3.10.7 | Plotting (the `Agg` back end, to files) | Matplotlib licence (PSF-style) |
| openpyxl | 3.1.5 | Excel workbooks | MIT |
| pypdf | 7.4.2 | PDF documents | BSD-3-Clause |
| python-docx | 1.2.0 | Word documents | MIT |
| tabulate | 0.9.0 | Tables as text | MIT |

Their dependencies, at the versions of `requirements.txt`: contourpy, cycler, et-xmlfile, fonttools, kiwisolver, lxml, packaging, pillow,
pyparsing, python-dateutil, pytz, typing-extensions and tzdata.

## What it does not hold

No shell (`sh`, `bash`, `busybox`), no package manager (`pip`, `apt`, `dpkg`, `npm`, `npx`, `corepack`), no compiler (`gcc`, `cc`, `make`),
no network tool (`curl`, `wget`, `nc`, `ssh`), no `perl`, no Python headers or static library, no test suites of the libraries. A sandbox has
no network by default, so nothing is installed at run time (design 10, section 10). `SandboxImageTests` checks this list on every build.

## Settings

| Variable | Value | Why |
|---|---|---|
| `PATH` | `/usr/local/bin:/usr/bin:/bin` | The interpreters |
| `LANG` | `C.UTF-8` | Text in UTF-8 |
| `PYTHONDONTWRITEBYTECODE` | `1` | The root is read-only; the byte code is compiled in the build, with hashes |
| `MPLBACKEND`, `MPLCONFIGDIR` | `Agg`, `/tmp/matplotlib` | Plots to files; matplotlib's cache in the temporary folder |

The image's user is 65534. The provider runs programs as 65534 and its own processes as 65533, on a read-only root, whatever the image says.

## Build

`./build.ps1 sandbox-image` builds it with BuildKit for `linux/amd64` (and `linux/arm64` with `-Platforms linux/amd64,linux/arm64`, which
needs an emulator or an arm64 builder), and writes `image.lock.json`: the digest of each platform's image, the bases' digests and the
libraries. The build is reproducible: the bases are pinned by digest, the wheels by hash, the time is `SOURCE_DATE_EPOCH` from the lock, the
byte code is compiled with `unchecked-hash`, and BuildKit rewrites every file's time (`rewrite-timestamp`). Two builds from the same inputs
give the same digest; `./build.ps1 sandbox-image -Verify` builds twice without the cache and fails when they differ.

The image is built and kept on the machine; it is pushed nowhere by the build. A release publishes it as one index of both platforms, and
names that index in the container provider's defaults (`ContainerSandboxOptions.DefaultPythonImage` and `DefaultJavaScriptImage`), so that a
deployment pulls it by digest: `build.ps1 release-images` exports the index as an OCI archive whose platforms must be the digests of this
lock and records its digest here as `index`; `build.ps1 sandbox-image-defaults -Registry <registry>` writes
`<registry>/prism-agents-sandbox@<index>` into the defaults on the release commit; and the publish job pushes the archive with its digests
kept and checks that the registry received that index ([the release procedure](../../docs/operations/release.md)). Until a release does,
the defaults are Prism-RAG's stock images, and a deployment that wants this one names it (`Prism:Agents:Sandbox:Container:PythonImage` and
`JavaScriptImage`, both to the same reference).

## Scan and signature

`./build.ps1 sandbox-image-scan` scans the image for known vulnerabilities with Trivy, pinned by digest, and fails on a finding of high or
critical severity that [`vulnerability-exceptions.txt`](vulnerability-exceptions.txt) does not accept, each acceptance with its reason and an
expiry. A release also writes its CycloneDX bill of materials with the same scanner. Signing is deferred by the owner's decision of
2026-12-23, as it is for the packages: the release job has a marked placeholder, and nothing unsigned is published.

## Another image

An operator who needs other libraries builds an image `FROM` this one, adds them in its build (never at run time), and names it by digest in
the provider's settings. A custom image is supported when it passes `SandboxImageTests`: run them with `PRISM_AGENTS_SANDBOX_IMAGE` set to its
reference (`name@sha256:…`) and `PRISM_AGENTS_SANDBOX_IMAGE_LIBRARIES` to the modules it must import, separated by commas.
