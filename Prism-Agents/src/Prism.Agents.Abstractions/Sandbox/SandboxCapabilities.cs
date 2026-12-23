namespace Prism.Agents.Sandbox;

/// <summary>What a sandbox provider supports (design 10, section 1; design 03, section 5). A declaration must be true: <c>TCK-SANDBOX</c>
/// tests each capability declared, and a request that needs a capability the provider does not declare is refused with
/// <c>sandbox.control_unavailable</c>.</summary>
[Flags]
public enum SandboxCapabilities
{
    /// <summary>Nothing beyond running a program.</summary>
    None = 0,

    /// <summary>Files can be copied into a sandbox.</summary>
    FileInput = 1,

    /// <summary>Files a program wrote can be listed and copied out.</summary>
    FileOutput = 2,

    /// <summary>A sandbox is kept for its tenant and session between executions (design 10, section 3).</summary>
    Sessions = 4,

    /// <summary>The provider can enforce a list of network destinations (design 10, section 5).</summary>
    NetworkAllowList = 8,

    /// <summary>Files are copied as streams, without being held in memory whole.</summary>
    StreamedFiles = 16,

    /// <summary>Code in a sandbox can call a tool of the host. Not supported in version 1.0 (design 10, section 12).</summary>
    HostToolCalls = 32,
}
