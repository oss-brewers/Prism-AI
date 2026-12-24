using System.Globalization;
using Docker.DotNet.Models;

namespace Prism.Agents.Sandbox.Container;

/// <summary>How every container of the provider is created (design 10, sections 4 to 7; SBX-5, SBX-6, SBX-7, SBX-8), as Prism-RAG's provider
/// made them, with the runtime, the system-call filter and the processor-time and file-size limits added: programs run as the unprivileged user
/// 65534, and the container's own processes as another unprivileged user, on a read-only root file system; every capability dropped and no new privileges; the engine's default seccomp filter or a stricter one; no
/// network, or with a network list an internal network whose one neighbour is the sandbox's egress proxy (<see cref="ContainerEgress"/>);
/// no host mount, no engine socket, no host namespace; memory with no swap, processors and processes limited; a size-limited
/// temporary folder in memory, <c>noexec</c> and <c>nosuid</c>; the work in a fresh volume; a fixed environment with nothing of the host's; no
/// log kept by the engine; and an init process that reaps what a program leaves behind.</summary>
internal static class ContainerHardening
{
    /// <summary>The unprivileged user and group every program runs as.</summary>
    public const int Nobody = 65534;

    /// <summary>The unprivileged user and group of the container's own processes, its init and the process that keeps it alive: another user than
    /// the programs', so that no program can trace or signal them (the escape set's <c>ptrace</c> of process 1).</summary>
    public const int Keeper = 65533;

    /// <summary>The label every container and volume of the provider carries; the sweep finds them by it.</summary>
    public const string Label = "prism.agents.sandbox";

    /// <summary>The label with the time, in Unix seconds, after which a sweep removes the container or volume.</summary>
    public const string ExpiresLabel = Label + ".expires";

    /// <summary>The label with the tenant a container was made for; absent on a container of the warm pool.</summary>
    public const string TenantLabel = Label + ".tenant";

    /// <summary>The label with the session a container was made for; absent on a container of the warm pool.</summary>
    public const string SessionLabel = Label + ".session";

    /// <summary>The label with the name of a container's volume.</summary>
    public const string VolumeLabel = Label + ".volume";

    /// <summary>The fixed environment of every sandbox: a home folder, a locale and the interpreters' settings. The image's own variables
    /// (its path among them) remain; nothing of the host's is added (design 10, section 6).</summary>
    public static IReadOnlyList<string> Environment(SandboxLimits limits) =>
    [
        "HOME=/tmp",
        "LANG=C.UTF-8",
        "PYTHONDONTWRITEBYTECODE=1",
        "PYTHONUNBUFFERED=1",
        "NODE_OPTIONS=--max-old-space-size=" + Math.Max(16, limits.MemoryBytes / (1024 * 1024) * 3 / 4).ToString(CultureInfo.InvariantCulture),
    ];

    /// <summary>The parameters of a sandbox's container.</summary>
    /// <param name="image">The image, pinned by digest.</param>
    /// <param name="language">The language, whose idle command keeps the container alive between executions.</param>
    /// <param name="limits">The limits of each execution.</param>
    /// <param name="runtime">The OCI runtime; the engine's default when empty.</param>
    /// <param name="volume">The fresh volume of the work.</param>
    /// <param name="labels">The labels.</param>
    /// <param name="seccompProfile">A stricter system-call filter, as JSON; the engine's default when null.</param>
    /// <param name="egress">The internal network and proxy of a sandbox with a network list; none when null.</param>
    /// <returns>The parameters.</returns>
    /// <remarks>The processor-time limit is a soft limit with a hard limit a second above it, so that a process that reaches it is ended by
    /// <c>SIGXCPU</c> (exit code 152), which names the limit, rather than by <c>SIGKILL</c>, which an out-of-memory kill also gives.</remarks>
    public static CreateContainerParameters Parameters(string image, ContainerLanguage language, SandboxLimits limits, string? runtime, string volume,
        IDictionary<string, string> labels, string? seccompProfile, SandboxEgress? egress = null)
    {
        var security = new List<string> { "no-new-privileges" };
        if (!string.IsNullOrWhiteSpace(seccompProfile))
        {
            security.Add("seccomp=" + seccompProfile);
        }

        var cpuSeconds = (long)Math.Max(1, Math.Ceiling(limits.CpuTime.TotalSeconds));
        return new CreateContainerParameters
        {
            Image = image,
            Cmd = [.. language.Idle],
            User = $"{Keeper}:{Keeper}",
            WorkingDir = "/",
            Env = [.. Environment(limits), .. egress is null ? [] : ContainerEgress.Environment(egress.ProxyAddress)],
            Labels = labels,
            NetworkDisabled = egress is null,
            AttachStdin = false,
            AttachStdout = false,
            AttachStderr = false,
            OpenStdin = false,
            Tty = false,
            HostConfig = new HostConfig
            {
                Runtime = string.IsNullOrWhiteSpace(runtime) ? null : runtime.Trim(),
                NetworkMode = egress?.Network ?? "none",
                DNS = egress is null ? [] : [ContainerEgress.NoResolver],
                DNSOptions = egress is null ? [] : ["timeout:1", "attempts:1"],
                ReadonlyRootfs = true,
                Privileged = false,
                CapDrop = ["ALL"],
                SecurityOpt = security,
                IpcMode = "private",
                Memory = limits.MemoryBytes,
                MemorySwap = limits.MemoryBytes,
                NanoCPUs = (long)(limits.Processors * 1_000_000_000),
                PidsLimit = limits.Processes,
                Ulimits =
                [
                    new Ulimit { Name = "cpu", Soft = cpuSeconds, Hard = cpuSeconds + 1 },
                    new Ulimit { Name = "fsize", Soft = limits.WorkDiskBytes, Hard = limits.WorkDiskBytes },
                    new Ulimit { Name = "nofile", Soft = 1024, Hard = 1024 },
                ],
                Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,nodev,size=" + limits.TempDiskBytes.ToString(CultureInfo.InvariantCulture) },
                Mounts = [new Mount { Type = "volume", Source = volume, Target = ContainerLanguage.Root, VolumeOptions = new VolumeOptions { NoCopy = true } }],
                LogConfig = new LogConfig { Type = "none" },
                Init = true,
                AutoRemove = false,
            },
        };
    }
}
