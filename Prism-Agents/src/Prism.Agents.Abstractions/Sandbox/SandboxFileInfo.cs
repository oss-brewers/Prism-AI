namespace Prism.Agents.Sandbox;

/// <summary>A file that a program left in a sandbox's work folder (design 10, sections 1 and 15).</summary>
/// <param name="Name">Its name, relative to the work folder.</param>
/// <param name="Length">Its length in bytes.</param>
public sealed record SandboxFileInfo(string Name, long Length);
