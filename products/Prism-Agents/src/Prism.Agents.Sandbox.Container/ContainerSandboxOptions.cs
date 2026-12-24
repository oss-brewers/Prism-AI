using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Prism.Agents.Sandbox.Container;

/// <summary>The container provider's settings, under <c>Prism:Agents:Sandbox:Container</c> (design 10, section 7). The limits of each sandbox
/// are not here: they come with each acquisition, from the deployment's, the tenant's and the agent's policy (<c>Prism:Agents:Sandbox</c>).</summary>
public sealed class ContainerSandboxOptions
{
    /// <summary>The configuration section: <c>Prism:Agents:Sandbox:Container</c>.</summary>
    public const string SectionName = "Prism:Agents:Sandbox:Container";

    /// <summary>Python 3.13 (slim), pinned by the digest of its multi-platform index; Prism-RAG's stock image until the first release of the project's own (WP-6.7), whose digest replaces it.</summary>
    public static readonly string DefaultPythonImage = "python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7";

    /// <summary>Node.js 22 (slim), pinned by the digest of its multi-platform index; Prism-RAG's stock image until the first release of the project's own (WP-6.7), whose digest replaces it.</summary>
    public static readonly string DefaultJavaScriptImage = "node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb";

    /// <summary>The address of the engine's API, such as <c>unix:///run/podman/podman.sock</c>; the platform's default socket or pipe when null.
    /// The engine is the operator's own endpoint, which the outbound guard does not cover.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The OCI runtime each container is created with (design 10, section 2): empty for the engine's default, which gives the
    /// shared-kernel level; <c>runsc</c> for gVisor, the user-space-kernel level; a Kata runtime for a virtual machine. The level is measured,
    /// not taken from this name.</summary>
    public string? Runtime { get; set; }

    /// <summary>The image Python runs in, pinned by digest (<c>name@sha256:…</c>); a tag alone is refused with <c>sandbox.image_not_pinned</c>.</summary>
    public string PythonImage { get; set; } = DefaultPythonImage;

    /// <summary>The image JavaScript runs in, pinned by digest.</summary>
    public string JavaScriptImage { get; set; } = DefaultJavaScriptImage;

    /// <summary>How many created containers that have never run code are kept ready for each image and set of limits, from 0 to 16. Default: 1.</summary>
    public int WarmPool { get; set; } = 1;

    /// <summary>How long a container may exist before a sweep removes it, whoever made it: the bound on what a process that died leaves behind.
    /// Positive, at most one day. Default: 1 hour.</summary>
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How often expired containers and volumes are swept, the first time when the host starts. Positive. Default: 5 minutes.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>A system-call filter stricter than the engine's default, as the JSON of a seccomp profile; the engine's default when null. The
    /// filter can never be turned off.</summary>
    public string? SeccompProfile { get; set; }

    /// <summary>The timeout of each call to the engine's API (NFR-REL-3), above the longest execution. Positive. Default: 15 minutes.</summary>
    public TimeSpan EngineTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The deployment's own endpoints, each a host, an address, <c>host:port</c> or a URI, such as the database's host: no sandbox's
    /// proxy connects to any of their addresses, whatever a network list allows (design 10, section 5). The engine's address, when it is reached
    /// over the network, is added; <see cref="ContainerSandboxBuilderExtensions.AddContainerSandbox"/> adds the hosts of the PostgreSQL stores'
    /// connection string (<c>Prism:Agents:Stores:PostgreSql:ConnectionString</c>). Private, loopback and link-local addresses are refused anyway.</summary>
    public IList<string> DeploymentEndpoints { get; set; } = [];

    /// <summary>How many sandboxes the provider holds at once, kept for their sessions or in use, from 1 to 1024 (design 10, section 3; WP-9.4,
    /// R-13). An acquisition that would make one more first removes the sandbox of the session unused the longest; when every sandbox is in use it
    /// is refused as busy, before anything is made. Default: 32.</summary>
    public int MaxSandboxes { get; set; } = 32;

    /// <summary>How many sandboxes the provider holds at once for one tenant (for the executor, one caller), from 1 to <see cref="MaxSandboxes"/>:
    /// the tenant's own session unused the longest gives way first, so that no tenant takes the provider's whole room. Default: 8.</summary>
    public int MaxSandboxesPerTenant { get; set; } = 8;

    /// <summary>Whether each sandbox's volume is made with the size of its work folder (<see cref="SandboxLimits.WorkDiskBytes"/>), by the local
    /// volume driver's <c>size</c> option, which the engine honours only on an XFS data root mounted with project quotas, and refuses elsewhere
    /// (design 10, section 4; WP-9.4, R-12). Off by default: without it the work folder is held by the file-size limit of each process, the size
    /// checked after each execution, and the disk watch, which ends a session whose work folder reaches its size between executions.</summary>
    public bool SizedWorkVolume { get; set; }

    /// <summary>The image of a language.</summary>
    /// <param name="language">The language, such as <c>python</c>.</param>
    /// <returns>The image reference.</returns>
    public string ImageOf(string language) => string.Equals(language, "javascript", StringComparison.OrdinalIgnoreCase) ? JavaScriptImage : PythonImage;

    /// <summary>Reads <see cref="SectionName"/> of a configuration over these settings; a key that is absent leaves its setting as it is.</summary>
    /// <param name="configuration">The configuration.</param>
    public void Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        Endpoint = section[nameof(Endpoint)] is { Length: > 0 } endpoint ? new Uri(endpoint, UriKind.Absolute) : Endpoint;
        Runtime = section[nameof(Runtime)] ?? Runtime;
        PythonImage = section[nameof(PythonImage)] ?? PythonImage;
        JavaScriptImage = section[nameof(JavaScriptImage)] ?? JavaScriptImage;
        WarmPool = section[nameof(WarmPool)] is { Length: > 0 } pool ? int.Parse(pool, CultureInfo.InvariantCulture) : WarmPool;
        MaxAge = Time(section[nameof(MaxAge)]) ?? MaxAge;
        SweepInterval = Time(section[nameof(SweepInterval)]) ?? SweepInterval;
        SeccompProfile = section[nameof(SeccompProfile)] ?? SeccompProfile;
        EngineTimeout = Time(section[nameof(EngineTimeout)]) ?? EngineTimeout;
        MaxSandboxes = section[nameof(MaxSandboxes)] is { Length: > 0 } most ? int.Parse(most, CultureInfo.InvariantCulture) : MaxSandboxes;
        MaxSandboxesPerTenant = section[nameof(MaxSandboxesPerTenant)] is { Length: > 0 } tenant ? int.Parse(tenant, CultureInfo.InvariantCulture) : MaxSandboxesPerTenant;
        SizedWorkVolume = section[nameof(SizedWorkVolume)] is { Length: > 0 } sized ? bool.Parse(sized) : SizedWorkVolume;
        foreach (var own in section.GetSection(nameof(DeploymentEndpoints)).GetChildren().Select(c => c.Value).OfType<string>())
        {
            if (!DeploymentEndpoints.Contains(own, StringComparer.OrdinalIgnoreCase))
            {
                DeploymentEndpoints.Add(own);
            }
        }
    }

    private static TimeSpan? Time(string? text) => text is { Length: > 0 } ? TimeSpan.Parse(text, CultureInfo.InvariantCulture) : null;
}
