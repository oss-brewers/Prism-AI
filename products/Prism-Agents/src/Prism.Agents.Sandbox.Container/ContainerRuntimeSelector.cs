namespace Prism.Agents.Sandbox.Container;

/// <summary>The isolation level of an OCI runtime (design 10, section 2; SBX-3). The name only bounds the level: a sandbox whose kernel release
/// is the engine host's shares its kernel, whatever its runtime is called, and a runtime the map does not know is the shared-kernel level.</summary>
internal static class ContainerRuntimeSelector
{
    /// <summary>The level a runtime's name stands for: <c>runsc</c> (gVisor) the user-space kernel, a Kata runtime a virtual machine, anything
    /// else (the engine's default, <c>runc</c>, <c>crun</c>, an unknown name) the shared kernel.</summary>
    /// <param name="runtime">The runtime's name, as the engine reports it; empty for the engine's default.</param>
    /// <returns>The level the name stands for.</returns>
    public static SandboxIsolation LevelOf(string? runtime)
    {
        var name = runtime?.Trim() ?? string.Empty;
        if (name.Equals("runsc", StringComparison.OrdinalIgnoreCase) || name.StartsWith("runsc-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("io.containerd.runsc.", StringComparison.OrdinalIgnoreCase))
        {
            return SandboxIsolation.UserSpaceKernel;
        }

        return name.Contains("kata", StringComparison.OrdinalIgnoreCase) ? SandboxIsolation.VirtualMachine : SandboxIsolation.SharedKernel;
    }

    /// <summary>The level a sandbox was established at: the level of the runtime the engine gave its container, unless the kernel release the
    /// sandbox sees is the engine host's, or either is unknown, which is the shared kernel.</summary>
    /// <param name="runtime">The runtime the engine reports for the sandbox's container.</param>
    /// <param name="sandboxKernel">The kernel release read inside the sandbox.</param>
    /// <param name="hostKernel">The kernel release of the engine's host.</param>
    /// <returns>The level.</returns>
    public static SandboxIsolation Establish(string? runtime, string? sandboxKernel, string? hostKernel)
    {
        var sandbox = sandboxKernel?.Trim();
        var host = hostKernel?.Trim();
        if (string.IsNullOrEmpty(sandbox) || string.IsNullOrEmpty(host) || string.Equals(sandbox, host, StringComparison.Ordinal))
        {
            return SandboxIsolation.SharedKernel;
        }

        return LevelOf(runtime);
    }
}
