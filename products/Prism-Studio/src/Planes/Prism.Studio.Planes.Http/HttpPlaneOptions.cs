using System.Net;

namespace Prism.Studio.Planes.Http;

/// <summary>The settings of one plane bound over HTTP, under <c>Prism:Studio:Planes:&lt;Model|Agent|Run&gt;</c> (L06, section 4; L11, section 1).</summary>
public sealed class HttpPlaneOptions
{
    /// <summary>The component's address: its root, under which its own routes are.</summary>
    public Uri? Address { get; set; }

    /// <summary>How long a read may take.</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a write may take.</summary>
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many times a read, or a write with an idempotency key, is tried again after a failure that a retry can mend.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>The first wait before a call is tried again; it doubles, with jitter.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The consecutive failures that open the plane's circuit.</summary>
    public int BreakerFailures { get; set; } = 5;

    /// <summary>How long an open circuit refuses calls before one is let through to try.</summary>
    public TimeSpan BreakerOpenFor { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The most calls that may wait on the component at once, streams apart: past it a call fails at once, so that a slow component
    /// cannot hold every thread and connection of the host.</summary>
    public int MaxConcurrentCalls { get; set; } = 64;

    /// <summary>The path under the address at which the component's API is mapped, such as <c>agents-api/</c> for Prism-Agents' reference host;
    /// empty for the root.</summary>
    public string? PathBase { get; set; }

    /// <summary>The root every route is relative to.</summary>
    internal Uri Root
    {
        get
        {
            var address = Address ?? throw new InvalidOperationException("An HTTP plane has no address.");
            var text = address.ToString();
            var root = new Uri(text.EndsWith('/') ? text : text + "/", UriKind.Absolute);
            return PathBase is { Length: > 0 } path ? new Uri(root, path.Trim('/') + "/") : root;
        }
    }

    /// <summary>The address of the health route, which is at the component's root and never under its path base.</summary>
    internal Uri Health
    {
        get
        {
            var address = Address ?? throw new InvalidOperationException("An HTTP plane has no address.");
            var text = address.ToString();
            return new Uri(new Uri(text.EndsWith('/') ? text : text + "/", UriKind.Absolute), "health/ready");
        }
    }
}

/// <summary>The HTTP handler of the planes over HTTP: one for the process, replaceable by a test.</summary>
public sealed class HttpPlaneHandler(HttpMessageHandler handler)
{
    /// <summary>A handler of the process's own: connections renewed every two minutes so that a moved address is followed; no redirect is followed,
    /// so that a call cannot be led to another host with the token.</summary>
    public HttpPlaneHandler()
        : this(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None })
    {
    }

    /// <summary>The handler.</summary>
    public HttpMessageHandler Handler { get; } = handler;
}
