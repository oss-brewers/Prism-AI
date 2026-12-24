using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>The executor's side of the remote sandbox protocol 1.1 (<c>docs/sandbox-protocol.md</c>). The messages are written here from the
/// document, apart from the client's, so that the executor is held to the document and not to the client's code.</summary>
internal static class ExecutorProtocol
{
    /// <summary>The version the executor speaks.</summary>
    public const string Version = "1.1";

    /// <summary>The header that names the version of a request and of its answer.</summary>
    public const string VersionHeader = "Prism-Sandbox-Protocol";

    /// <summary>Camel case, nulls left out.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string NameOf(SandboxIsolation level) => level switch
    {
        SandboxIsolation.UserSpaceKernel => "user-space-kernel",
        SandboxIsolation.VirtualMachine => "virtual-machine",
        _ => "shared-kernel",
    };

    public static SandboxIsolation? LevelOf(string? name) => name switch
    {
        null => null,
        "shared-kernel" => SandboxIsolation.SharedKernel,
        "user-space-kernel" => SandboxIsolation.UserSpaceKernel,
        "virtual-machine" => SandboxIsolation.VirtualMachine,
        _ => throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", $"'{name}' is not an isolation level."),
    };

    public static WireLimits LimitsOf(SandboxLimits limits) => new()
    {
        TimeoutMs = (long)Math.Ceiling(limits.WallClock.TotalMilliseconds),
        MemoryBytes = limits.MemoryBytes,
        CpuCount = limits.Processors,
        CpuTimeMs = (long)Math.Ceiling(limits.CpuTime.TotalMilliseconds),
        Processes = limits.Processes,
        DiskBytes = limits.WorkDiskBytes,
        TempDiskBytes = limits.TempDiskBytes,
        OutputBytes = limits.OutputBytes,
        FileBytes = limits.FileBytes,
        ExecutionFileBytes = limits.ExecutionFileBytes,
        ExecutionFiles = limits.ExecutionFiles,
    };
}

/// <summary>A refusal of a request: its status, its code, the control that is missing where one is, and a message that names no credential and
/// no content (protocol, section 6).</summary>
internal sealed class ExecutorRefusal(HttpStatusCode status, string code, string message, string? control = null, TimeSpan? retryAfter = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    public string Code { get; } = code;

    public string? Control { get; } = control;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

internal sealed record WireLimits
{
    public long? TimeoutMs { get; init; }

    public long? MemoryBytes { get; init; }

    public double? CpuCount { get; init; }

    public long? CpuTimeMs { get; init; }

    public int? Processes { get; init; }

    public long? DiskBytes { get; init; }

    public long? TempDiskBytes { get; init; }

    public long? OutputBytes { get; init; }

    public long? FileBytes { get; init; }

    public long? ExecutionFileBytes { get; init; }

    public int? ExecutionFiles { get; init; }
}

internal sealed record WireNetwork(string? Mode, IReadOnlyList<string>? Destinations);

internal sealed record WireSession(string? Id, long? IdleSeconds);

internal sealed record WireFile(string? Name, string? Content);

internal sealed record WireFileInfo(string Name, long Length);

/// <summary>What a request asks of a sandbox: the members that <c>POST /execute</c> and <c>POST /sessions/{id}</c> share.</summary>
internal interface IWireSpec
{
    string? Language { get; }

    long? TimeoutMs { get; }

    long? MemoryBytes { get; }

    WireLimits? Limits { get; }

    WireNetwork? Network { get; }

    bool? AllowNetwork { get; }

    string? MinimumIsolation { get; }
}

internal sealed record WireExecute : IWireSpec
{
    public string? Language { get; init; }

    public string? Code { get; init; }

    public Dictionary<string, JsonElement>? Inputs { get; init; }

    public IReadOnlyList<WireFile>? Files { get; init; }

    public long? TimeoutMs { get; init; }

    public long? MemoryBytes { get; init; }

    public bool? AllowNetwork { get; init; }

    public WireLimits? Limits { get; init; }

    public WireNetwork? Network { get; init; }

    public WireSession? Session { get; init; }

    public string? MinimumIsolation { get; init; }
}

internal sealed record WireOpen : IWireSpec
{
    public string? Language { get; init; }

    public long? TimeoutMs { get; init; }

    public long? MemoryBytes { get; init; }

    public bool? AllowNetwork { get; init; }

    public WireLimits? Limits { get; init; }

    public WireNetwork? Network { get; init; }

    public long? IdleSeconds { get; init; }

    public string? MinimumIsolation { get; init; }
}

internal sealed record WireExecuteAnswer
{
    public int ExitCode { get; init; }

    public required string Stdout { get; init; }

    public required string Stderr { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public JsonElement? Result { get; init; }

    public IReadOnlyList<WireFile>? Files { get; init; }

    public double DurationMs { get; init; }

    public bool TimedOut { get; init; }

    public required string Isolation { get; init; }

    public string? ImageDigest { get; init; }

    public required WireLimits LimitsApplied { get; init; }

    public required IReadOnlyList<string> LimitsReached { get; init; }

    public bool OutputTruncated { get; init; }

    public bool SessionReset { get; init; }

    public required IReadOnlyList<WireFileInfo> OutputFiles { get; init; }
}

internal sealed record WireOpenAnswer(bool IsNew, string Isolation, string? ImageDigest, WireLimits LimitsApplied, long IdleSeconds);

internal sealed record WireNetworkCapability(bool AllowList);

internal sealed record WireCapabilities
{
    public required string ProtocolVersion { get; init; }

    public required IReadOnlyList<string> ProtocolVersions { get; init; }

    public required string Isolation { get; init; }

    public required IReadOnlyList<string> Languages { get; init; }

    public string? ImageDigest { get; init; }

    public bool Sessions { get; init; }

    public bool FileStreams { get; init; }

    public required WireNetworkCapability Network { get; init; }

    public required WireLimits Limits { get; init; }

    public long MaxIdleSeconds { get; init; }
}

internal sealed record WireHealth(IReadOnlyList<string> Languages);

internal sealed record WireFileList(IReadOnlyList<WireFileInfo> Files);

internal sealed record WireEnded(bool Ended);

internal sealed record WireError(string Error, string? Code, string? Control);
