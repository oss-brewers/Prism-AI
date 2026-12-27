using System.Text.Json;

namespace Prism.Studio.Publishing;

/// <summary>A change that waits for a second person (T6.6): a publication, with who asked and when.</summary>
/// <param name="Id">The change.</param>
/// <param name="Kind"><c>publication</c>.</param>
/// <param name="Solution">The solution's slug.</param>
/// <param name="Design">The design's slug.</param>
/// <param name="RequestedBy">Who asked, by subject.</param>
/// <param name="RequestedAt">When.</param>
public sealed record PendingChange(Guid Id, string Kind, string Solution, string Design, string RequestedBy, DateTimeOffset RequestedAt)
{
    /// <summary>What was asked: the draft's hash and the notes.</summary>
    public JsonElement? Request { get; init; }

    /// <summary>Who may decide: the approvers the policy names, or every member who may publish.</summary>
    public IReadOnlyList<string> Approvers { get; init; } = [];

    /// <summary>Whether the caller may decide it: never the one who asked.</summary>
    public bool CanDecide { get; init; }
}

/// <summary>Studio's own pending changes, which the inbox lists under <c>st:</c> and decides once.</summary>
public interface IPendingChanges
{
    /// <summary>The open changes of the workspace.</summary>
    ValueTask<IReadOnlyList<PendingChange>> ListAsync(CancellationToken ct);

    /// <summary>Decides a change once: an approval applies it as the approver, a rejection leaves nothing changed.</summary>
    ValueTask<Result<PendingChange>> DecideAsync(Guid id, bool approve, string? comment, CancellationToken ct);
}
