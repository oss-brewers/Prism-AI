using System.Globalization;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Agents;

/// <summary>
/// The opaque handles the agentic tools show a model instead of identifiers (design document 06, section 14.3):
/// <c>d1</c>, <c>d2</c>… for documents, kept with the documents' names so that progress can say what is read; passages
/// are shown by the numbers of the run's citation registry, which are also what the model cites.
/// </summary>
public sealed class AgenticHandles
{
    private readonly Lock _gate = new();
    private readonly Dictionary<DocumentId, string> _handles = [];
    private readonly Dictionary<string, (DocumentId Document, string? Name)> _documents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The handle of a document, given the first time it is asked for; a name given is kept with it.</summary>
    public string Of(DocumentId document, string? name = null)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(document, out var handle))
            {
                handle = $"d{(_handles.Count + 1).ToString(CultureInfo.InvariantCulture)}";
                _handles[document] = handle;
                _documents[handle] = (document, null);
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                _documents[handle] = (document, name);
            }

            return handle;
        }
    }

    /// <summary>The document a handle names, or null when no tool gave it.</summary>
    public DocumentId? Find(string? handle)
    {
        lock (_gate)
        {
            return handle is not null && _documents.TryGetValue(handle.Trim(), out var entry) ? entry.Document : null;
        }
    }

    /// <summary>The name of the document a handle names, or null when it is not known.</summary>
    public string? NameOf(string? handle)
    {
        lock (_gate)
        {
            return handle is not null && _documents.TryGetValue(handle.Trim(), out var entry) ? entry.Name : null;
        }
    }
}
