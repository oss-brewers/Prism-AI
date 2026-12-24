using System.Globalization;
using Microsoft.Agents.AI;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Memory;

/// <summary>The scope of a memory provider's reads and writes (design 07, section 5; MEM-4, MEM-7): the tenant always, and the agent, the user
/// and the session as its level asks. The runtime gives it to the provider from the run; a provider never chooses it.</summary>
public sealed record MemoryScope
{
    /// <summary>The tenant; every scope includes it.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The level of the scope.</summary>
    public required MemoryScopeLevel Level { get; init; }

    /// <summary>The agent, at the levels <see cref="MemoryScopeLevel.Agent"/>, <see cref="MemoryScopeLevel.User"/> and
    /// <see cref="MemoryScopeLevel.Session"/>.</summary>
    public string? Agent { get; init; }

    /// <summary>The user, at the levels <see cref="MemoryScopeLevel.User"/> and <see cref="MemoryScopeLevel.Session"/>; a run with no user has no
    /// memory at those levels.</summary>
    public UserId? User { get; init; }

    /// <summary>The session, at the level <see cref="MemoryScopeLevel.Session"/>.</summary>
    public SessionId? Session { get; init; }

    /// <summary>The run that asks. It is not part of the scope: a provider keys what it writes by it, since the exchange of a run can be handed
    /// to it again after a restart (design 07, section 4).</summary>
    public RunId? Run { get; init; }

    /// <summary>Whether the scope can be served: a level that needs a user has one.</summary>
    public bool IsComplete => Level is MemoryScopeLevel.Tenant or MemoryScopeLevel.Agent || User is not null;

    /// <summary>The scope as one key, for a store that partitions by it: the tenant, the level and the parts the level includes.</summary>
    public string Key => string.Join('\u001F', new[]
    {
        Tenant.Value, Level.ToString().ToLowerInvariant(), Agent ?? string.Empty, User?.Value ?? string.Empty, Session?.Value ?? string.Empty,
    });

    /// <summary>The scope of a run at a level: the parts of the run the level includes, and no others.</summary>
    /// <param name="level">The level.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="user">The run's user, where it has one.</param>
    /// <param name="session">The run's session.</param>
    /// <param name="run">The run.</param>
    /// <returns>The scope.</returns>
    public static MemoryScope For(MemoryScopeLevel level, TenantId tenant, string agent, UserId? user, SessionId session, RunId? run = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        return level switch
        {
            MemoryScopeLevel.Tenant => new MemoryScope { Tenant = tenant, Level = level, Run = run },
            MemoryScopeLevel.Agent => new MemoryScope { Tenant = tenant, Level = level, Agent = agent, Run = run },
            MemoryScopeLevel.User => new MemoryScope { Tenant = tenant, Level = level, Agent = agent, User = user, Run = run },
            MemoryScopeLevel.Session => new MemoryScope { Tenant = tenant, Level = level, Agent = agent, User = user, Session = session, Run = run },
            _ => throw new ArgumentOutOfRangeException(nameof(level), level, string.Create(CultureInfo.InvariantCulture, $"No memory scope level {(int)level}.")),
        };
    }

    /// <summary>The same run's scope at another level.</summary>
    /// <param name="level">The level.</param>
    /// <returns>The scope.</returns>
    /// <exception cref="InvalidOperationException">The scope does not hold the parts the level needs: only a session scope can be narrowed to
    /// every level.</exception>
    public MemoryScope At(MemoryScopeLevel level) => level switch
    {
        MemoryScopeLevel.Tenant => this with { Level = level, Agent = null, User = null, Session = null },
        MemoryScopeLevel.Agent => this with { Level = level, Agent = Agent ?? throw Missing("agent"), User = null, Session = null },
        MemoryScopeLevel.User => this with { Level = level, Agent = Agent ?? throw Missing("agent"), Session = null },
        MemoryScopeLevel.Session => this with { Level = level, Agent = Agent ?? throw Missing("agent"), Session = Session ?? throw Missing("session") },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, string.Create(CultureInfo.InvariantCulture, $"No memory scope level {(int)level}.")),
    };

    /// <summary>The scope of the run that a provider is asked for, as the runtime gives it: the session scope of the run, from the agent of the
    /// invocation. Null outside a run of Prism-Agents.</summary>
    /// <param name="agent">The agent of the invocation (<c>InvokingContext.Agent</c> or <c>InvokedContext.Agent</c>).</param>
    /// <returns>The scope, or null.</returns>
    public static MemoryScope? Of(AIAgent? agent) => agent?.GetService(typeof(MemoryScope)) as MemoryScope;

    private static InvalidOperationException Missing(string part) =>
        new($"The scope has no {part}; narrow the run's session scope, which has every part.");
}
