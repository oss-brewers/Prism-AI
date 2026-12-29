using System.Globalization;

namespace Prism.Studio.Infrastructure.Limits;

/// <summary>A limit of requests in a fixed window (L08, section 6).</summary>
/// <param name="Name">What it counts: <c>app</c>, <c>app-caller</c>, <c>key</c>, <c>publish</c>, <c>test</c>, <c>signin</c>.</param>
/// <param name="Count">How many in a window.</param>
/// <param name="Window">The window.</param>
public sealed record RateLimit(string Name, int Count, TimeSpan Window)
{
    /// <summary>An app's requests: 600 a minute.</summary>
    public static RateLimit App { get; } = new("app", 600, TimeSpan.FromMinutes(1));

    /// <summary>One caller's requests of an app: 30 a minute.</summary>
    public static RateLimit AppCaller { get; } = new("app-caller", 30, TimeSpan.FromMinutes(1));

    /// <summary>A key's requests of the API: 1,200 a minute.</summary>
    public static RateLimit Key { get; } = new("key", 1200, TimeSpan.FromMinutes(1));

    /// <summary>A workspace's publications: 60 a minute.</summary>
    public static RateLimit Publish { get; } = new("publish", 60, TimeSpan.FromMinutes(1));

    /// <summary>A person's test runs in a workspace: 30 a minute.</summary>
    public static RateLimit Test { get; } = new("test", 30, TimeSpan.FromMinutes(1));
}

/// <summary>Whether a request is admitted, and when its window ends.</summary>
public sealed record RateDecision(bool Admitted, DateTimeOffset Reset)
{
    /// <summary>The seconds until a refused request can be made again.</summary>
    public int RetryAfterSeconds { get; init; }

    /// <summary>Admitted.</summary>
    public static RateDecision Admit(DateTimeOffset reset) => new(true, reset);

    /// <summary>Refused until the window ends.</summary>
    public static RateDecision Refuse(DateTimeOffset reset, DateTimeOffset now) =>
        new(false, reset) { RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling((reset - now).TotalSeconds)) };

    /// <summary>The error of a refused request: <c>studio.rate_limited</c>, with <c>Retry-After</c>.</summary>
    public Error ToError(string what) => StudioErrors.Create(StudioErrors.RateLimited, $"Too many requests {what}; try again in {RetryAfterSeconds} second(s).") with
    {
        Details = new Dictionary<string, string> { ["retryAfter"] = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture) },
    };
}

/// <summary>Limits requests by key, across the instances of the deployment (L08, section 6). Limits on tokens and cost are Prism Gateway's quotas.</summary>
public interface IRateLimiter
{
    /// <summary>Takes one request of a key under a limit.</summary>
    ValueTask<RateDecision> TryAcquireAsync(RateLimit limit, string key, CancellationToken ct);
}
