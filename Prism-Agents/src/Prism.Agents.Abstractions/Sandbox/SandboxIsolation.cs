namespace Prism.Agents.Sandbox;

/// <summary>How far a sandbox is kept from the host (design 10, section 2; SBX-2). The levels are ordered: a higher level satisfies a lower
/// minimum (<see cref="SandboxIsolationLevels.Satisfies"/>).</summary>
public enum SandboxIsolation
{
    /// <summary>No isolation that the runtime can establish. Never enough for code: no minimum is below <see cref="SharedKernel"/>.</summary>
    None = 0,

    /// <summary>The sandbox shares the host's kernel, as an OCI engine's default runtime does. One kernel flaw exposes the host.</summary>
    SharedKernel = 1,

    /// <summary>System calls are served by a kernel in user space, as gVisor does.</summary>
    UserSpaceKernel = 2,

    /// <summary>Each sandbox has a kernel of its own in a virtual machine, as Kata Containers gives.</summary>
    VirtualMachine = 3,
}

/// <summary>The order of the isolation levels (design 10, section 2).</summary>
public static class SandboxIsolationLevels
{
    /// <summary>Whether a level satisfies a minimum: it is the same level or a higher one.</summary>
    /// <param name="level">The level a provider or a sandbox gives.</param>
    /// <param name="minimum">The level required.</param>
    /// <returns>Whether the level is enough.</returns>
    public static bool Satisfies(this SandboxIsolation level, SandboxIsolation minimum) => level >= minimum;

    /// <summary>The higher of two levels: the minimum that two policies, each of which may only raise it, give together.</summary>
    /// <param name="a">A level.</param>
    /// <param name="b">Another level.</param>
    /// <returns>The higher level.</returns>
    public static SandboxIsolation Max(SandboxIsolation a, SandboxIsolation b) => a >= b ? a : b;
}
