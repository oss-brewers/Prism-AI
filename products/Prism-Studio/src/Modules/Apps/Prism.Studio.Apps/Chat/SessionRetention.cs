using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Chat;

/// <summary>
/// The retention of sessions (T9.1; L02, section 8), a job of the apps role under its maintenance lease: in each workspace whose retention keeps
/// sessions for a number of days, the sessions no run holds that were last active before then are deleted as a person's deletion is, with their
/// transcript, their attachments and the component's session; and an attachment no turn named is deleted a day after its upload.
/// </summary>
public sealed partial class SessionRetention(StudioDataSource source, SystemScope system, IConversationStore conversations, IAttachmentStore attachments, ChatService chat,
    TimeProvider time, ILogger<SessionRetention> logger)
{
    /// <summary>How long an attachment no turn named is kept.</summary>
    public static readonly TimeSpan UnboundAttachments = TimeSpan.FromDays(1);

    /// <summary>The most sessions one pass deletes in a workspace.</summary>
    public const int Batch = 200;

    /// <summary>Applies the retention once; how many sessions it deleted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var kept = new List<(WorkspaceId Workspace, int Days)>();
        var unbound = new List<WorkspaceId>();
        using (system.Begin("session-retention"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using (var command = tx.Command("SELECT workspace_id, sessions_days FROM prism_studio.workspace_retention WHERE sessions_days IS NOT NULL"))
            {
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    kept.Add((new WorkspaceId(reader.GetString(0)), reader.GetInt32(1)));
                }
            }

            await using (var command = tx.Command("SELECT DISTINCT workspace_id FROM prism_studio.attachments WHERE session_id IS NULL AND created_at < @before"))
            {
                command.Parameters.AddWithValue("before", now - UnboundAttachments);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    unbound.Add(new WorkspaceId(reader.GetString(0)));
                }
            }
        }

        var deleted = 0;
        foreach (var (workspace, days) in kept)
        {
            foreach (var session in await conversations.ListInactiveAsync(workspace, now - TimeSpan.FromDays(days), Batch, ct))
            {
                try
                {
                    if ((await chat.DeleteSessionAsync(session, ct)).IsSuccess)
                    {
                        deleted++;
                    }
                }
                catch (PlaneException exception)
                {
                    LogUndeleted(logger, session.Id, exception.Error.Code);
                }
            }
        }

        foreach (var workspace in unbound)
        {
            await attachments.DeleteUnboundAsync(workspace, now - UnboundAttachments, ct);
        }

        return deleted;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The session {Session} is past its workspace's retention and could not be deleted ({Code}); the next pass tries again.")]
    private static partial void LogUndeleted(ILogger logger, Guid session, string code);
}
