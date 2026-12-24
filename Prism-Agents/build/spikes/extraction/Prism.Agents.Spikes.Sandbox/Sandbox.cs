using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

// Lifted from Prism-RAG src/BuildingBlocks/PrismRag.Abstractions/Sandbox/Sandbox.cs. What changed, and why, is marked "Spike:".
// Spike: ISandboxAccess (the operator's one selected sandbox, read from Prism-RAG's settings and plugin registry) is left behind: in
// Prism-Agents a provider is chosen by configuration and tenant policy (SandboxPolicyEvaluator, WP-6.1).
namespace Prism.Agents.Spikes.Sandbox;

/// <summary>What a sandbox lets code do.</summary>
[Flags]
public enum SandboxCapabilities
{
    /// <summary>Run code and return its output.</summary>
    None = 0,

    /// <summary>Code can read files that are passed in.</summary>
    FileInput = 1 << 0,

    /// <summary>Code can leave files to be collected.</summary>
    FileOutput = 1 << 1,

    /// <summary>Code can reach the network, under the policy of the sandbox.</summary>
    NetworkAccess = 1 << 2,

    /// <summary>Code can install packages.</summary>
    PackageInstall = 1 << 3,
}

/// <summary>What a sandbox is and where its limits lie.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SandboxDescriptor
{
    /// <summary>The id of the sandbox.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to administrators.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The languages it runs, for example <c>python</c>.</summary>
    public required IReadOnlyList<string> Languages { get; init; }

    /// <summary>What it lets code do.</summary>
    public SandboxCapabilities Capabilities { get; init; } = SandboxCapabilities.None;

    /// <summary>The longest one execution may take.</summary>
    public TimeSpan MaximumTimeout { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The most memory one execution may use, in bytes.</summary>
    public long MaximumMemoryBytes { get; init; } = 512L * 1024 * 1024;

    // Spike: "JsonSchemaDocument SettingsSchema" is left behind. It is the form Prism-RAG's admin console renders for the settings an
    // administrator saves in its settings service; Prism-Agents configures a provider with .NET options (design 01 section 11).
}

/// <summary>A file passed into or collected from a sandbox.</summary>
/// <param name="Name">The file name, without a path.</param>
/// <param name="Content">The bytes.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SandboxFile(string Name, ReadOnlyMemory<byte> Content);

/// <summary>Code to run.</summary>
/// <param name="Language">The language.</param>
/// <param name="Code">The code.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SandboxRequest(string Language, string Code)
{
    /// <summary>Named inputs, each as JSON.</summary>
    public IReadOnlyDictionary<string, string> Inputs { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>Files to place where the code can read them.</summary>
    public IReadOnlyList<SandboxFile> Files { get; init; } = [];

    /// <summary>How long the code may run, or null for the sandbox's own limit.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>How much memory the code may use, in bytes, or null for the sandbox's own limit.</summary>
    public long? MemoryLimitBytes { get; init; }

    /// <summary>True to let the code reach the network, where the sandbox allows that at all.</summary>
    public bool AllowNetwork { get; init; }

    // Spike: "IReadOnlyDictionary<string, string> Settings" is left behind: the administrator's saved settings, secrets revealed, which
    // Prism-RAG's ISandboxAccess filled in from its settings service and secret store on every request.
}

/// <summary>What running the code produced.</summary>
/// <param name="ExitCode">The exit status, where 0 is success.</param>
/// <param name="StandardOutput">What the code wrote to standard output.</param>
/// <param name="StandardError">What the code wrote to standard error.</param>
public sealed record SandboxResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>The value the code returned, as JSON.</summary>
    public string? Result { get; init; }

    /// <summary>The files the code left.</summary>
    public IReadOnlyList<SandboxFile> Files { get; init; } = [];

    /// <summary>How long it ran.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>True when the code was stopped because it ran too long.</summary>
    public bool TimedOut { get; init; }

    /// <summary>True when the code ran to the end and exited with 0.</summary>
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

/// <summary>Runs untrusted code away from the platform.</summary>
public interface ICodeSandbox
{
    /// <summary>What the sandbox is.</summary>
    SandboxDescriptor Descriptor { get; }

    /// <summary>Runs code and returns what it produced. Code that fails is a result, not an exception.</summary>
    Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken);

    /// <summary>Says whether the sandbox can run code now.</summary>
    // Spike: Prism-RAG's HealthReport (HealthState, Description, Data) became WP-6.1's Prism.Agents.Sandbox.SandboxHealth (Healthy, Description).
    Task<Prism.Agents.Sandbox.SandboxHealth> CheckHealthAsync(CancellationToken cancellationToken);
}
