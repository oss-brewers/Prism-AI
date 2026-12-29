namespace Prism.Studio;

/// <summary>A solution: the designs and apps that make one AI solution (L01, section 1).</summary>
public readonly record struct SolutionId(Guid Value)
{
    /// <summary>A new, time-ordered identifier.</summary>
    public static SolutionId New(TimeProvider time) => new(Ids.Next(time));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("N");
}

/// <summary>A design: an agent, a team, a flow or a context layer of a solution.</summary>
public readonly record struct DesignId(Guid Value)
{
    /// <summary>A new, time-ordered identifier.</summary>
    public static DesignId New(TimeProvider time) => new(Ids.Next(time));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("N");
}

/// <summary>A published version of a design.</summary>
public readonly record struct DesignVersionId(Guid Value)
{
    /// <summary>A new, time-ordered identifier.</summary>
    public static DesignVersionId New(TimeProvider time) => new(Ids.Next(time));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("N");
}

/// <summary>An app: how a published design reaches people.</summary>
public readonly record struct AppId(Guid Value)
{
    /// <summary>A new, time-ordered identifier.</summary>
    public static AppId New(TimeProvider time) => new(Ids.Next(time));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("N");
}

/// <summary>A session of an app: a conversation, or a sequence of runs that share variables.</summary>
public readonly record struct SessionId(Guid Value)
{
    /// <summary>A new, time-ordered identifier.</summary>
    public static SessionId New(TimeProvider time) => new(Ids.Next(time));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("N");
}

internal static class Ids
{
    public static Guid Next(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return Guid.CreateVersion7(time.GetUtcNow());
    }
}
