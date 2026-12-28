using System.Reflection;
using Microsoft.AspNetCore.Http;

namespace Prism.Studio.Planes.Context;

/// <summary>The settings of the context plane, under <c>Prism:Studio:Planes:Context</c> (L06, sections 4 and 7).</summary>
public sealed class ContextPlaneOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Planes:Context";

    /// <summary>The operator's allow-list of the addresses a binding over HTTP may name (<see cref="Infrastructure.Http.EndpointAllowList"/>).</summary>
    public IList<string> AllowedEndpoints { get; } = [];

    /// <summary>How long a read may take.</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a write may take.</summary>
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a forwarded request may take, unless it is a stream, which has no limit (L06, section 7.2).</summary>
    public TimeSpan ForwardTimeout { get; set; } = TimeSpan.FromSeconds(100);

    /// <summary>How many times a read is tried again after a failure that a retry can mend.</summary>
    public int ReadRetries { get; set; } = 2;

    /// <summary>The first wait before a read is tried again; it doubles, with jitter.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The consecutive failures of a binding that open its circuit.</summary>
    public int BreakerFailures { get; set; } = 5;

    /// <summary>How long an open circuit refuses calls before one is let through to try.</summary>
    public TimeSpan BreakerOpenFor { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a binding's catalogue is kept before its entity tags are asked about again.</summary>
    public TimeSpan CatalogueCacheFor { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The API version of Prism-RAG this build was tested against; a deployment of another major version is unsupported.</summary>
    public string TestedApiVersion { get; set; } = BuiltAgainst;

    /// <summary>The API version the build embedded.</summary>
    public static string BuiltAgainst { get; } =
        typeof(ContextPlaneOptions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "PrismStudio.Tested.prism-rag")?.Value ?? "1.0.0";

    /// <summary>Whether a version is one this Studio supports: the same major version as the one it was tested against.</summary>
    public bool Supports(string? version) =>
        Major(version) is { } major && major == Major(TestedApiVersion);

    private static int? Major(string? version) =>
        version is { Length: > 0 } && int.TryParse(version.TrimStart('v', 'V').Split('.', '-', '+')[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            ? major
            : null;
}

/// <summary>Prism-RAG embedded in this process (L06, sections 1 and 7.2), where the host has the role <c>context</c>: its request pipeline, which an
/// in-process binding calls with no socket, and the services it runs with.</summary>
public interface IEmbeddedContextHost
{
    /// <summary>Prism-RAG's request pipeline.</summary>
    RequestDelegate Pipeline { get; }

    /// <summary>The services of Prism-RAG's pipeline; each request runs in a scope of its own.</summary>
    IServiceProvider Services { get; }
}
