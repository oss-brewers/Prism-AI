namespace PrismRag.Agents;

/// <summary>The settings of the Agents module, under <see cref="Section"/>.</summary>
internal sealed record AgentsOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "PrismRag:Agents";

    /// <summary>The most tokens of a session's history a run is given as <c>sys.history</c>, counted roughly, four characters a token.</summary>
    public int HistoryTokenBudget { get; init; } = 4000;

    /// <summary>How long an attachment no run took is kept.</summary>
    public TimeSpan AttachmentLifetime { get; init; } = TimeSpan.FromDays(1);

    /// <summary>The largest attachment.</summary>
    public long MaximumAttachmentBytes { get; init; } = 25L * 1024 * 1024;

    /// <summary>How long a finished run, with its events, is kept.</summary>
    public TimeSpan RunRetention { get; init; } = TimeSpan.FromDays(90);

    /// <summary>How often the retention job looks for runs and attachments to remove.</summary>
    public TimeSpan RetentionInterval { get; init; } = TimeSpan.FromHours(1);
}
