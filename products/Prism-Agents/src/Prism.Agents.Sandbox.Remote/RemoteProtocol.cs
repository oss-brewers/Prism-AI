using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Agents.Sandbox.Remote;

/// <summary>The messages of the remote sandbox protocol, versions 1.0 and 1.1 (<c>docs/sandbox-protocol.md</c>; design 10, section 8). Every
/// member of 1.1 is optional, so a message of either version reads as these records; members a peer sends that are not here are ignored.</summary>
internal static class RemoteProtocol
{
    /// <summary>The version the client speaks.</summary>
    public const string Version = "1.1";

    /// <summary>The header that names the version of a request and of its answer.</summary>
    public const string VersionHeader = "Prism-Sandbox-Protocol";

    /// <summary>The settings of every message: camel case, nulls left out, numbers strict.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The wire name of an isolation level.</summary>
    public static string? NameOf(SandboxIsolation level) => level switch
    {
        SandboxIsolation.SharedKernel => "shared-kernel",
        SandboxIsolation.UserSpaceKernel => "user-space-kernel",
        SandboxIsolation.VirtualMachine => "virtual-machine",
        _ => null,
    };

    /// <summary>The level of a wire name: an executor that names none, or one this client does not know, is at the shared-kernel level
    /// (design 10, section 8.3).</summary>
    public static SandboxIsolation LevelOf(string? name) => name switch
    {
        "user-space-kernel" => SandboxIsolation.UserSpaceKernel,
        "virtual-machine" => SandboxIsolation.VirtualMachine,
        _ => SandboxIsolation.SharedKernel,
    };

    /// <summary>The session id on the wire: the SHA-256 of the tenant and the session, so that an executor never learns either, and no two
    /// tenants share one (protocol, section 4).</summary>
    public static string SessionIdOf(Tenancy.TenantId tenant, SessionId session) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tenant.Value + "\n" + session.Value)));

    /// <summary>The limits of a sandbox on the wire, all of them.</summary>
    public static ProtocolLimits LimitsOf(SandboxLimits limits, TimeSpan wallClock) => new()
    {
        TimeoutMs = Milliseconds(wallClock),
        MemoryBytes = limits.MemoryBytes,
        CpuCount = limits.Processors,
        CpuTimeMs = Milliseconds(limits.CpuTime),
        Processes = limits.Processes,
        DiskBytes = limits.WorkDiskBytes,
        TempDiskBytes = limits.TempDiskBytes,
        OutputBytes = limits.OutputBytes,
        FileBytes = limits.FileBytes,
        ExecutionFileBytes = limits.ExecutionFileBytes,
        ExecutionFiles = limits.ExecutionFiles,
    };

    /// <summary>The limits of a spec that are above an executor's most, by their names on the wire; none when the executor names no most.</summary>
    public static IEnumerable<(string Control, string Asked, string Most)> Above(ProtocolLimits asked, ProtocolLimits? most)
    {
        if (most is null)
        {
            yield break;
        }

        foreach (var (name, value, ceiling) in new (string, double?, double?)[]
        {
            ("timeoutMs", asked.TimeoutMs, most.TimeoutMs), ("memoryBytes", asked.MemoryBytes, most.MemoryBytes), ("limits.cpuCount", asked.CpuCount, most.CpuCount),
            ("limits.cpuTimeMs", asked.CpuTimeMs, most.CpuTimeMs), ("limits.processes", asked.Processes, most.Processes), ("limits.diskBytes", asked.DiskBytes, most.DiskBytes),
            ("limits.tempDiskBytes", asked.TempDiskBytes, most.TempDiskBytes), ("limits.outputBytes", asked.OutputBytes, most.OutputBytes),
            ("limits.fileBytes", asked.FileBytes, most.FileBytes), ("limits.executionFileBytes", asked.ExecutionFileBytes, most.ExecutionFileBytes),
            ("limits.executionFiles", asked.ExecutionFiles, most.ExecutionFiles),
        })
        {
            if (value is { } v && ceiling is { } c && v > c)
            {
                yield return (name, v.ToString(CultureInfo.InvariantCulture), c.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>A version's major and minor numbers; null when it is not a version.</summary>
    public static (int Major, int Minor)? Parse(string? version)
    {
        var parts = version?.Split('.');
        return parts is { Length: >= 2 } && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            ? (major, minor)
            : null;
    }

    private static long Milliseconds(TimeSpan time) => (long)Math.Ceiling(time.TotalMilliseconds);
}

/// <summary>The limits of one execution on the wire (protocol, section 3.2): what a request asks, what an executor grants at most, and what an
/// answer says was applied.</summary>
internal sealed record ProtocolLimits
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

/// <summary>The network of a request: <c>none</c> or <c>allowList</c>, with its destinations as <c>host:port</c>.</summary>
internal sealed record ProtocolNetwork(string Mode, IReadOnlyList<string> Destinations);

/// <summary>A session of a request: its id and its idle limit.</summary>
internal sealed record ProtocolSession(string Id, long IdleSeconds);

/// <summary>A file inline: a name and its bytes in base64.</summary>
internal sealed record ProtocolFile(string Name, string Content);

/// <summary>A file of a listing: its name relative to the work folder and its length.</summary>
internal sealed record ProtocolFileInfo(string Name, long Length);

/// <summary>The answer of <c>GET /health</c>.</summary>
internal sealed record HealthAnswer(IReadOnlyList<string>? Languages);

/// <summary>The network part of the capabilities.</summary>
internal sealed record ProtocolNetworkCapability(bool AllowList);

/// <summary>The answer of <c>GET /capabilities</c> (1.1).</summary>
internal sealed record CapabilitiesAnswer
{
    public string? ProtocolVersion { get; init; }

    public IReadOnlyList<string>? ProtocolVersions { get; init; }

    public string? Isolation { get; init; }

    public IReadOnlyList<string>? Languages { get; init; }

    public string? ImageDigest { get; init; }

    public bool Sessions { get; init; }

    public bool FileStreams { get; init; }

    public ProtocolNetworkCapability? Network { get; init; }

    public ProtocolLimits? Limits { get; init; }

    public long? MaxIdleSeconds { get; init; }
}

/// <summary>The body of <c>POST /execute</c>: the members of 1.0, then those of 1.1.</summary>
internal sealed record ExecuteMessage
{
    public required string Language { get; init; }

    public required string Code { get; init; }

    public IReadOnlyDictionary<string, JsonElement> Inputs { get; init; } = new Dictionary<string, JsonElement>();

    public IReadOnlyList<ProtocolFile> Files { get; init; } = [];

    public long TimeoutMs { get; init; }

    public long? MemoryBytes { get; init; }

    public bool AllowNetwork { get; init; }

    public ProtocolLimits? Limits { get; init; }

    public ProtocolNetwork? Network { get; init; }

    public ProtocolSession? Session { get; init; }

    public string? MinimumIsolation { get; init; }
}

/// <summary>The answer of <c>POST /execute</c>.</summary>
internal sealed record ExecuteAnswer
{
    public int ExitCode { get; init; }

    public string? Stdout { get; init; }

    public string? Stderr { get; init; }

    public JsonElement? Result { get; init; }

    public IReadOnlyList<ProtocolFile>? Files { get; init; }

    public double? DurationMs { get; init; }

    public bool TimedOut { get; init; }

    public string? Isolation { get; init; }

    public string? ImageDigest { get; init; }

    public ProtocolLimits? LimitsApplied { get; init; }

    public IReadOnlyList<string>? LimitsReached { get; init; }

    public bool OutputTruncated { get; init; }

    public bool SessionReset { get; init; }

    public IReadOnlyList<ProtocolFileInfo>? OutputFiles { get; init; }
}

/// <summary>The body of <c>POST /sessions/{id}</c> (1.1).</summary>
internal sealed record OpenSessionMessage
{
    public required string Language { get; init; }

    public long TimeoutMs { get; init; }

    public long? MemoryBytes { get; init; }

    public ProtocolLimits? Limits { get; init; }

    public ProtocolNetwork? Network { get; init; }

    public long IdleSeconds { get; init; }

    public string? MinimumIsolation { get; init; }
}

/// <summary>The answer of <c>POST /sessions/{id}</c>.</summary>
internal sealed record OpenSessionAnswer
{
    public bool IsNew { get; init; }

    public string? Isolation { get; init; }

    public string? ImageDigest { get; init; }

    public ProtocolLimits? LimitsApplied { get; init; }

    public long? IdleSeconds { get; init; }
}

/// <summary>The answer of <c>GET /sessions/{id}/files</c>.</summary>
internal sealed record FileListAnswer(IReadOnlyList<ProtocolFileInfo>? Files);

/// <summary>The answer of <c>DELETE /sessions/{id}</c>.</summary>
internal sealed record EndSessionAnswer(bool Ended);

/// <summary>The body of an error answer: a message, and in 1.1 a code and the control that is missing.</summary>
internal sealed record ErrorAnswer(string? Error, string? Code, string? Control);
