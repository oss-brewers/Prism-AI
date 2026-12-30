using System.Text.Json;

namespace Prism.Studio.Workspaces;

/// <summary>How long a workspace keeps what it leaves behind, in days (T11.6; design 12, section 6.12); null keeps it until it is deleted, within
/// the deployment's bounds.</summary>
public sealed record RetentionSettings
{
    /// <summary>Run links, and the runs the components keep with them.</summary>
    public int? RunsDays { get; init; }

    /// <summary>Sessions no run holds, from their last activity.</summary>
    public int? SessionsDays { get; init; }

    /// <summary>The messages of a session.</summary>
    public int? TranscriptsDays { get; init; }

    /// <summary>Uploaded files.</summary>
    public int? UploadsDays { get; init; }

    /// <summary>The saved revisions of drafts.</summary>
    public int? DraftHistoryDays { get; init; }

    /// <summary>The calls of webhooks.</summary>
    public int? WebhookCallsDays { get; init; }

    /// <summary>Published versions that no app, no kept run and no pin refers to.</summary>
    public int? VersionsDays { get; init; }
}

/// <summary>A module's part of the retention work (T11.6): what it keeps of a workspace's, removed when it is older than the workspace says.</summary>
public interface IRetentionParticipant
{
    /// <summary>The part's name, in the work's log.</summary>
    string Name { get; }

    /// <summary>Removes what is older than the settings allow; the number of rows removed.</summary>
    ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What a part of Studio or a component did with a person's data.</summary>
/// <param name="Part">The part: a module's tables, or a component.</param>
/// <param name="Count">How many records it removed or exported.</param>
public sealed record PrivacyPart(string Part, int Count)
{
    /// <summary>What it exported, for an export.</summary>
    public JsonElement? Exported { get; init; }

    /// <summary>Why it could not, when it could not; the request then fails and is taken up again.</summary>
    public string? Error { get; init; }
}

/// <summary>A run a person started, as Studio links it to its component.</summary>
/// <param name="Run">The run.</param>
/// <param name="Component"><c>agents</c> or <c>workflow</c>.</param>
/// <param name="StartedAt">When it started.</param>
public sealed record SubjectRun(string Run, string Component, DateTimeOffset StartedAt);

/// <summary>The runs a person started, from the module that links runs to their components: what a component's part of a person's export reads
/// the component's records by, since no component lists a person's runs itself.</summary>
public interface ISubjectRuns
{
    /// <summary>The runs the subject started in the workspace, the newest first, at most <paramref name="limit"/>.</summary>
    ValueTask<IReadOnlyList<SubjectRun>> ListAsync(WorkspaceId workspace, string subject, int limit, CancellationToken ct);
}

/// <summary>A module's or a component's part of a person's request (T11.6): its records of the subject exported or deleted. Audit records are
/// not a part: they stay for their period, with the subject's identifier and nothing of their content.</summary>
public interface IPrivacyParticipant
{
    /// <summary>The part's name, in the report.</summary>
    string Name { get; }

    /// <summary>The part's records of the subject.</summary>
    ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct);

    /// <summary>Deletes the part's records of the subject; deleting again finds nothing.</summary>
    ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct);
}
