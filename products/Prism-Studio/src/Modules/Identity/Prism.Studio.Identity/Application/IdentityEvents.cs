using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>The integration events of the Identity module, written into Studio's outbox (L11, section 3: <c>outbox-dispatch</c>) in the transaction of
/// the module's context, so that an event is delivered if and only if the change it announces commits. An account belongs to no workspace: the
/// event carries none, which the outbox's row-level security admits only in the system scope, set for the rest of the transaction.</summary>
internal static class IdentityEvents
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Writes <see cref="UserDeleted"/>, <c>{ "userId": "&lt;id&gt;" }</c>, into the context's transaction, which the caller has begun.</summary>
    public static Task UserDeletedAsync(IdentityDbContext context, UserId user, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync(context, UserDeleted.EventType, JsonSerializer.Serialize(new { userId = user.Value.ToString("D") }, Web), now, ct);

    private static async Task WriteAsync(IdentityDbContext context, string type, string payload, DateTimeOffset now, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("An integration event is written in the transaction of the change it announces: begin one first.");
        }

        var id = Guid.CreateVersion7(now);
        var trace = Activity.Current?.Id;
        await context.Database.ExecuteSqlAsync($"SELECT set_config('prism.system_scope', 'on', true)", ct).ConfigureAwait(false);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO prism_studio.outbox_messages (id, workspace_id, type, payload, occurred_at, trace_parent, available_at)
            VALUES ({id}, NULL, {type}, {payload}::jsonb, {now}, {trace}, {now})
            """, ct).ConfigureAwait(false);
    }
}
