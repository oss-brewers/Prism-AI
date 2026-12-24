using Prism.Agents.Hosting;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Reads the cursor of a checkpoint (design 08, section 3.4; STA-5, STA-9): a cursor of this release's format as it is, one of an older
/// format upgraded one format at a time by the registered upgraders, and one of a newer format, or of an older one that no upgrader reads,
/// refused with <c>checkpoint.unsupported</c> and the versions named. A refused cursor ends its run; it is never resumed from.</summary>
internal sealed class RunCursorFormat(IEnumerable<IRunCursorUpgrader> upgraders)
{
    private readonly Dictionary<int, IRunCursorUpgrader> _upgraders = upgraders.GroupBy(u => u.FromVersion).ToDictionary(g => g.Key, g => g.Last());

    public RunCursor Read(RunCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (cursor.FormatVersion > RunCursor.CurrentFormatVersion)
        {
            throw Unsupported($"The checkpoint's cursor is of format {cursor.FormatVersion}, newer than the format {RunCursor.CurrentFormatVersion} that this release writes and reads; a release reads only what an earlier release of its major version wrote.");
        }

        var current = cursor;
        while (current.FormatVersion < RunCursor.CurrentFormatVersion)
        {
            if (!_upgraders.TryGetValue(current.FormatVersion, out var upgrader))
            {
                throw Unsupported($"The checkpoint's cursor is of format {current.FormatVersion}, and no upgrader to format {current.FormatVersion + 1} is registered (this release writes format {RunCursor.CurrentFormatVersion}).");
            }

            var next = upgrader.Upgrade(current);
            if (next is null || next.FormatVersion != current.FormatVersion + 1 || next.Run != current.Run || next.Tenant != current.Tenant)
            {
                throw Unsupported($"The upgrader of format {current.FormatVersion} did not give a cursor of format {current.FormatVersion + 1} for the same run.");
            }

            current = next;
        }

        return current;
    }

    private static AgentException Unsupported(string message) => new(AgentErrorCatalogue.Create(AgentErrorCodes.CheckpointUnsupported, message));
}
