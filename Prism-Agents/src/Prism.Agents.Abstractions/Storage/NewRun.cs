using Prism.Agents.Hosting;
using Prism.Agents.Internal;

namespace Prism.Agents.Storage;

/// <summary>A run to create, with its session and input, in one transaction (design 02, section 6, T0).</summary>
public sealed record NewRun
{
    private readonly IReadOnlyList<NewMessage> _input = [];

    /// <summary>The run.</summary>
    public required RunId Id { get; init; }

    /// <summary>The root of the run's tree; the run itself when null.</summary>
    public RunId? RootRun { get; init; }

    /// <summary>The parent run, for a child run.</summary>
    public RunId? ParentRun { get; init; }

    /// <summary>The parent's tool call that starts the run.</summary>
    public string? ParentCallId { get; init; }

    /// <summary>The level of delegation.</summary>
    public int Depth { get; init; }

    /// <summary>The session; created with <see cref="SessionDefaults"/> when it does not exist.</summary>
    public required SessionId Session { get; init; }

    /// <summary>The values of the session when it is new.</summary>
    public required NewSession SessionDefaults { get; init; }

    /// <summary>The end user.</summary>
    public UserId? User { get; init; }

    /// <summary>The agent.</summary>
    public required string AgentName { get; init; }

    /// <summary>The version of the agent.</summary>
    public required string AgentVersion { get; init; }

    /// <summary>The configuration hash of the version.</summary>
    public required string ConfigHash { get; init; }

    /// <summary>The idempotency key, unique in the tenant.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The hash of the request; a second create with the same key and another hash is refused.</summary>
    public string? RequestHash { get; init; }

    /// <summary>The version of the tenant's settings.</summary>
    public int? SettingsVersion { get; init; }

    /// <summary>The run's limits.</summary>
    public required RunLimits Limits { get; init; }

    /// <summary>Whether tools with side effects are not executed.</summary>
    public bool DryRun { get; init; }

    /// <summary>The trace, in the W3C form.</summary>
    public string? TraceParent { get; init; }

    /// <summary>How the run host begins the run.</summary>
    public RunStartMode Mode { get; init; }

    /// <summary>The input messages, appended to the session.</summary>
    public IReadOnlyList<NewMessage> Input { get => _input; init => _input = Frozen.List(value); }

    /// <summary>The tenant's quota on concurrent root runs, applied in the same transaction; none when null (TEN-6).</summary>
    public int? ConcurrentRunLimit { get; init; }

    /// <summary>When the run is created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
