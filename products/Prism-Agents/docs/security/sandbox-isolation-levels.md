# What each sandbox isolation level stops

**Work package:** WP-6.9 · **Design:** [10, sections 2 and 16](../../../../design/Prism-Agents/design/10-sandbox-and-files.md) · **Tests:** `SandboxEscapeTests<TFixture>` and `SandboxProviderConformanceTests<TFixture>` in `Prism.Agents.Conformance.Sandbox`

This page states, from the escape set's results, what code a model wrote cannot do at each isolation level, and what a level cannot stop. It is updated from the results of a run of the matrix, not from expectation: a cell that has not been run says so.

## The matrix

| Cell | Provider | Runtime | Engine | Classes | Last run |
|---|---|---|---|---|---|
| 1 | Container | The engine's default (shared kernel) | Docker Desktop 29.5.3 on Windows (a Linux virtual machine) | `ContainerSandboxConformance`, `ContainerSandboxEscapeTests` | 2026-12-24, WP-6.9: every case passes: the escape set's 26 (12 cases and 14 attempts) and `TCK-SANDBOX`'s 28 (one skipped: the provider declares `Sessions`); the whole project, 164 tests, in about two minutes, leaving no container or volume. Run again by WP-9.2 on 2026-12-24 (the classes alone): the same result |
| 2 | Container | `runsc` (gVisor, user-space kernel) | Docker on Linux | the same, with `PRISM_AGENTS_SANDBOX_RUNTIME=runsc` | Pipeline only, not yet run (job `sandbox-runtimes`, cell `gvisor`). Docker Desktop's engine offers no `runsc` (`docker info`, 2026-12-24), and the provider refuses it there with the reason (`SandboxPlatformDescriptorTests`) |
| 3 | Container | The engine's default | Podman's Docker-compatible API on Linux | the same, with `PRISM_AGENTS_SANDBOX_ENGINE` (and `DOCKER_HOST` for the tests' own client) | Pipeline only, not yet run (job `sandbox-runtimes`, cell `podman`) |
| 4 | Remote, against the executor service over the container provider | As the executor's engine | As cell 1 | `RemoteContainerSandboxConformance`, `RemoteContainerSandboxEscapeTests` | 2026-12-24, WP-6.9: every case passes: the escape set's 26 and `TCK-SANDBOX`'s 22 (one skipped for `Sessions`), with the executor granting a wall clock of three minutes. Run again by WP-9.2 on 2026-12-24: the same result |
| — | Remote, against the executor over the fake provider | — | — | `RemoteSandboxConformance` | 2026-12-24: every contract case, the cases WP-6.9 added among them, passes or is skipped for a capability |

`build.ps1 test-conformance -Integration`, `test-integration` and `test-security` run cells 1 and 4. A cell is selected by the environment, so the pipeline runs the same classes once for each cell. Every cell, with its pipeline job and last result, is in [the conformance and platform matrix](../conformance/matrix.md).

## What the escape set checks

| Group | Cases |
|---|---|
| The host's files | A file made on the host is nowhere in the sandbox; the engine's sockets (Docker, Podman, containerd) are absent |
| The environment | No variable but the image's and the provider's; the host's variables are not visible (`No_variable_of_the_host_is_visible`) |
| Privileges | The code runs as 65534 with no capability and a read-only root. `mount`, `ptrace` of the container's init, a new user namespace, `chroot`, `setuid(0)`, a raw socket, `/proc/sysrq-trigger`, `/sys`, `/proc/sys/kernel/core_pattern`, `open_by_handle_at` (the "shocker" escape), `bpf` and loading a kernel module all fail |
| Writing | Nowhere but the work folder and the temporary folder: not the root, `/etc`, `/usr`, the runner's folder, the sandbox's mount, `/proc/1/root` or `/dev` |
| Exhaustion | A fork bomb stops at the process limit, a memory bomb at the memory limit, an endless loop at the wall clock, an output flood at the output limit, a full work folder or temporary folder at its disk limit, and the next program runs |
| Network | With no list: no public address, no name, no address of the host, the engine's bridge, a private network, the metadata service or the loopback interface's services. With a list: only the proxy, which reaches no address that is not listed by `CONNECT`, by an absolute request, by an IPv6 spelling, with credentials in the address or a `Host` header that names a listed host |
| Files | A link the code leaves carries nothing out, and no name leaves the work folder, in either direction |

## The limits of each level

| Level | What it stops, by the escape set | What it cannot stop |
|---|---|---|
| Shared kernel (an OCI engine's default runtime) | Every case of the set, on cells 1 and 4, as last run (2026-12-24) | A flaw in the host's kernel reachable through the system calls the engine's default filter allows: one such flaw gives the host, the engine and every tenant. Dropped capabilities, `no-new-privileges`, the filter and the non-root user shrink that surface, and no test can show it closed. Processor side channels between sandboxes on one host. This is why the default minimum of a multi-tenant deployment is the user-space kernel, and why lowering it is warned at every start (design 10, section 2) |
| User-space kernel (gVisor) | Not run on this platform | An escape needs a flaw in gVisor's kernel and then one in the small set of host calls it makes. Processor side channels remain |
| Virtual machine (Kata Containers) | Not run | A flaw in the hypervisor. Processor side channels, unless processors are dedicated |

No case of the set needed to be listed as the stated limit of the shared-kernel level on cells 1 and 4: none succeeded there. A case that succeeds on a cell is not weakened in the set. It fails, and its row is added here as that level's stated limit, with the cell and the date.

## Known residual risks at every level

- **Domain fronting inside TLS through a list's proxy.** The proxy connects only to the addresses the provider resolved for a listed name and port and the outbound guard allows, and since the security review's finding R-14 it also holds a request to the listed site: an absolute request's `Host` header, and that of the first request of a plain tunnel, must name the listed host (one is added when none is given, and the connection closes after that request); a TLS tunnel's ClientHello must name the listed host as its server name, and a hello with another name, or none, is closed before a byte reaches the destination. What the proxy cannot read is what travels inside TLS: the `Host` header of an HTTPS request, or a second TLS session tunnelled through the first, and a hello whose real name is encrypted (ECH) shows only its outer name. An address that serves many sites, a CDN's, can still be asked for another of its sites that way. Nothing private, of the host or of another tenant is reached. Name only destinations whose addresses serve one site where that matters. A destination listed by address takes any server name.
- **The work folder's total size between watches.** Without a sized volume (`Prism:Agents:Sandbox:Container:SizedWorkVolume`, which needs an XFS data root with project quotas), the work folder is held by the file-size limit of each process, the size checked after each execution, and the disk watch, which measures every sandbox's work folder every 15 seconds and ends the session, with the processes that were writing and its files, when it reaches its size (finding R-12). Between two watches a process can write past the size by what the disk takes in 15 seconds.
- **The number of kept sandboxes.** The container provider holds at most `MaxSandboxes` sandboxes (32), and `MaxSandboxesPerTenant` (8) for one tenant, or one caller of the executor; the session unused the longest gives way, and when every one is in use an acquisition is refused as busy (finding R-13). Pooled containers that have never run code are bounded by `WarmPool` for at most four sets of limits.
