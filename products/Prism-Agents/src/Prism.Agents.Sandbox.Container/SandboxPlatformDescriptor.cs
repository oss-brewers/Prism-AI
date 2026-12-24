using System.Runtime.InteropServices;

namespace Prism.Agents.Sandbox.Container;

/// <summary>What the container provider supports on which platform (design 10, section 7; NFR-PRT-1): on Linux every level its runtimes give;
/// on Windows and macOS the engine runs containers inside its own Linux virtual machine, for development, at the shared-kernel level only. An
/// engine reached over the network is a Linux engine, whatever the provider's platform.</summary>
/// <param name="Platform">The platform, such as <c>linux</c>.</param>
/// <param name="Levels">The levels the provider can give there.</param>
internal sealed record SandboxPlatformDescriptor(string Platform, IReadOnlyList<SandboxIsolation> Levels)
{
    /// <summary>The descriptor of the platform the provider runs on, for its engine's address.</summary>
    /// <param name="endpoint">The engine's address; the local default when null.</param>
    /// <returns>The descriptor.</returns>
    public static SandboxPlatformDescriptor Current(Uri? endpoint) =>
        For(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx" : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" : "other",
            IsRemote(endpoint));

    /// <summary>The descriptor of a platform.</summary>
    /// <param name="platform">The platform: <c>linux</c>, <c>windows</c>, <c>osx</c>.</param>
    /// <param name="remoteEngine">Whether the engine is reached over the network.</param>
    /// <returns>The descriptor.</returns>
    public static SandboxPlatformDescriptor For(string platform, bool remoteEngine = false) =>
        platform == "linux" || remoteEngine
            ? new(remoteEngine ? platform + " (remote engine)" : platform, [SandboxIsolation.SharedKernel, SandboxIsolation.UserSpaceKernel, SandboxIsolation.VirtualMachine])
            : new(platform, [SandboxIsolation.SharedKernel]);

    /// <summary>Whether a runtime can be used on this platform, and why not.</summary>
    /// <param name="runtime">The runtime's name; empty for the engine's default.</param>
    /// <param name="reason">Why not, when it cannot.</param>
    /// <returns>Whether it can.</returns>
    public bool Supports(string? runtime, out string reason)
    {
        var level = ContainerRuntimeSelector.LevelOf(runtime);
        if (Levels.Contains(level))
        {
            reason = string.Empty;
            return true;
        }

        reason = $"The runtime '{runtime}' gives the level {level}, which the container provider cannot give on {Platform}: there the engine runs containers inside its own "
            + "Linux virtual machine, for development, at the shared-kernel level only. Run the provider on Linux with the runtime installed, or use the engine's default runtime.";
        return false;
    }

    private static bool IsRemote(Uri? endpoint) => endpoint is not null && endpoint.Scheme is "tcp" or "http" or "https" or "ssh"
        && !(endpoint.IsLoopback && endpoint.Scheme is "tcp" or "http");
}
