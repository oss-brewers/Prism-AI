using System.Text.Json;

namespace Prism.Studio.Apps;

/// <summary>An event of a run in Studio's one vocabulary (L07, section 4): its identifier <c>&lt;component sequence&gt;.&lt;index&gt;</c>, empty for a
/// transient event; its type; and its data.</summary>
public sealed record StudioEvent(string Id, string Type, JsonElement Data)
{
    /// <summary>Whether the event is transient: a delta or a snapshot, with no identifier, never replayed.</summary>
    public bool IsTransient => Id.Length == 0;
}
