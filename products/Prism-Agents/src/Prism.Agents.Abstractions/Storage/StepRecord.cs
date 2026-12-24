using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A step as the journal holds it (design 02, section 4.5).</summary>
public sealed record StepRecord
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The step's index, from 0.</summary>
    public required int Index { get; init; }

    /// <summary>Where the step is.</summary>
    public required StepState State { get; init; }

    /// <summary>The model's response.</summary>
    public required ModelResponseRecord Response { get; init; }

    /// <summary>The SHA-256 of the response, in lower-case hexadecimal.</summary>
    public required string ResponseSha256 { get; init; }

    /// <summary>The calls the response requested, in order.</summary>
    public required IReadOnlyList<ToolCallView> Calls { get; init; }

    /// <summary>When the step was committed.</summary>
    public DateTimeOffset? CommittedAt { get; init; }

    /// <summary>The segment that committed it.</summary>
    public string? CommittedBy { get; init; }
}
