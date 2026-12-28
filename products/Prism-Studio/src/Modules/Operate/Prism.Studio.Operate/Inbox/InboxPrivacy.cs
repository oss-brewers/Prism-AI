using System.Text.Json;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Inbox;

/// <summary>The Operate module's part of a person's request (T11.6): their notifications of the inbox and their choice of email.</summary>
public sealed class InboxPrivacy(StudioDataSource source) : IPrivacyParticipant
{
    /// <inheritdoc />
    public string Name => "inbox";

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (PersonOf(subject) is not { } person)
        {
            return new PrivacyPart(Name, 0);
        }

        await using var tx = await source.BeginForAsync(by.Workspace, ct);
        await using var read = tx.Command("SELECT kind, title, created_at, read_at FROM prism_studio.notifications WHERE workspace_id = @w AND user_id = @u ORDER BY created_at");
        read.Parameters.AddWithValue("w", by.Workspace.Value);
        read.Parameters.AddWithValue("u", person);
        var rows = new List<object>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new { kind = reader.GetString(0), title = reader.GetString(1), at = reader.GetFieldValue<DateTimeOffset>(2), readAt = reader.IsDBNull(3) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(3) });
        }

        return new PrivacyPart(Name, rows.Count) { Exported = JsonSerializer.SerializeToElement(rows) };
    }

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (PersonOf(subject) is not { } person)
        {
            return new PrivacyPart(Name, 0);
        }

        await using var tx = await source.BeginForAsync(by.Workspace, ct);
        var removed = 0;
        foreach (var table in (string[])["notifications", "notification_settings"])
        {
            await using var delete = tx.Command($"DELETE FROM prism_studio.{table} WHERE workspace_id = @w AND user_id = @u");
            delete.Parameters.AddWithValue("w", by.Workspace.Value);
            delete.Parameters.AddWithValue("u", person);
            removed += await delete.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new PrivacyPart(Name, removed);
    }

    private static Guid? PersonOf(string subject) =>
        Guid.TryParse(subject.StartsWith("user:", StringComparison.Ordinal) ? subject[5..] : subject, out var person) ? person : null;
}
