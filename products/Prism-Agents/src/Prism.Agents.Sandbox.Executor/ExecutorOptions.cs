using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>The executor's settings, under <c>Prism:Agents:Sandbox:Executor</c> (design 10, section 9; protocol, section 8).</summary>
internal sealed class ExecutorOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Prism:Agents:Sandbox:Executor";

    /// <summary>The callers the executor accepts, each with its bearer token. The caller's name separates its sessions from every other's.</summary>
    public List<ExecutorCaller> Callers { get; set; } = [];

    /// <summary>Sandboxes in use at once. Default: 4.</summary>
    public int MaxConcurrentSandboxes { get; set; } = 4;

    /// <summary>Requests that may wait for a sandbox, queued fairly by caller. Default: 16.</summary>
    public int MaxQueue { get; set; } = 16;

    /// <summary>How long a request waits for a sandbox before the answer is "busy". Default: 10 seconds.</summary>
    public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>What a busy answer tells the client to wait, in its <c>Retry-After</c>. Default: 2 seconds.</summary>
    public TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The most the executor grants one execution (design 10, section 4).</summary>
    public SandboxLimitsOptions Limits { get; set; } = new();

    /// <summary>Whether a request's network list may be enforced, by the container provider's egress proxy. Default: false.</summary>
    public bool AllowNetwork { get; set; }

    /// <summary>The longest idle limit of a session. Default: one hour.</summary>
    public TimeSpan MaxIdle { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The idle limit of a session whose request names none. Default: 10 minutes.</summary>
    public TimeSpan DefaultIdle { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often sessions past their idle limit are ended. Default: 15 seconds.</summary>
    public TimeSpan ReapInterval { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>A caller of the executor: a name and a bearer token.</summary>
internal sealed class ExecutorCaller
{
    /// <summary>The caller's name: letters, digits, hyphens, underscores and dots, as a tenant id.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The caller's bearer token, at least 32 characters.</summary>
    public string Token { get; set; } = string.Empty;
}

/// <summary>Validates <c>Prism:Agents:Sandbox:Executor</c> when the executor starts: outside the <c>Development</c> environment a caller is
/// required (design 10, section 9), each with a name and a token of at least 32 characters; the limits, the capacity and the times positive.</summary>
internal sealed class ExecutorOptionsValidator(IHostEnvironment environment) : IValidateOptions<ExecutorOptions>
{
    public ValidateOptionsResult Validate(string? name, ExecutorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        const string Section = ExecutorOptions.SectionName;
        if (options.Callers.Count == 0 && !environment.IsDevelopment())
        {
            errors.Add($"{Section}:Callers: no caller is configured, and the executor refuses to run code for anyone unauthenticated outside the Development environment.");
        }

        foreach (var (caller, index) in options.Callers.Select((c, i) => (c, i)))
        {
            if (Tenancy.TenantId.TryParse(caller.Name, out _) is false)
            {
                errors.Add($"{Section}:Callers:{index}:Name: '{caller.Name}' is not a caller's name (letters, digits, hyphens, underscores and dots).");
            }

            if (caller.Token is not { Length: >= 32 })
            {
                errors.Add($"{Section}:Callers:{index}:Token: a token has at least 32 characters.");
            }
        }

        if (options.Callers.GroupBy(c => c.Name, StringComparer.Ordinal).Any(g => g.Count() > 1))
        {
            errors.Add($"{Section}:Callers: a caller's name is given twice.");
        }

        if (options.MaxConcurrentSandboxes is < 1 or > 1024)
        {
            errors.Add($"{Section}:MaxConcurrentSandboxes: from 1 to 1024.");
        }

        if (options.MaxQueue is < 0 or > 10_000)
        {
            errors.Add($"{Section}:MaxQueue: from 0 to 10000.");
        }

        foreach (var (key, time) in new[] { ("QueueTimeout", options.QueueTimeout), ("RetryAfter", options.RetryAfter), ("MaxIdle", options.MaxIdle), ("DefaultIdle", options.DefaultIdle), ("ReapInterval", options.ReapInterval) })
        {
            if (time <= TimeSpan.Zero)
            {
                errors.Add($"{Section}:{key}: positive.");
            }
        }

        foreach (var limit in SandboxLimits.FromOptions(options.Limits).NotPositive())
        {
            errors.Add($"{Section}:Limits:{limit}: positive.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
