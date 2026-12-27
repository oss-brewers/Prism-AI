using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// One of a dataset's ordered ingestion template pins (L02, section 3; L04, section 6): the first whose <c>match</c>
/// accepts a document configures its ingestion, and the last has no <c>match</c>. A dataset without pins ingests with its
/// parsing mode until C6.6 replaces it.
/// </summary>
internal sealed class DatasetTemplatePin : IWorkspaceOwned
{
    private DatasetTemplatePin()
    {
        Reference = string.Empty;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    /// <summary>Its place among the dataset's pins, from 0.</summary>
    public int Position { get; private set; }

    /// <summary>The pinned reference, <c>name@sha256:…</c> or <c>builtin/name@sha256:…</c>.</summary>
    public string Reference { get; private set; }

    /// <summary>The version it resolved to when it was pinned.</summary>
    public Guid TemplateVersionId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static DatasetTemplatePin Create(Guid id, WorkspaceId workspace, DatasetId dataset, int position, string reference, Guid version, DateTimeOffset now) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        DatasetId = dataset,
        Position = position,
        Reference = reference,
        TemplateVersionId = version,
        CreatedAt = now,
    };
}
