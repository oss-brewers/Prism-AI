namespace PrismRag.Templates.Contracts;

/// <summary>A template to export: a version, or the current one when none is named.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">The version's number.</param>
public sealed record ExportTemplateItem(string Kind, string Name, int? Version = null);

/// <summary>What to export (<c>POST /templates:export</c>): templates, with the tenant templates and skills they name.</summary>
/// <param name="Templates">The templates.</param>
public sealed record ExportTemplatesRequest(IReadOnlyList<ExportTemplateItem> Templates);

/// <summary>What importing one template or skill of an archive did.</summary>
/// <param name="Name">The template's or skill's name.</param>
/// <param name="Outcome"><c>created</c>, <c>existed</c> (a version with its identity was there) or <c>unresolved</c>.</param>
public sealed record ImportEntry(string Name, string Outcome)
{
    /// <summary>The template's kind; null for a skill.</summary>
    public string? Kind { get; init; }

    /// <summary>The template version's number, or the skill version's hash.</summary>
    public string? Version { get; init; }

    /// <summary>The identity, <c>sha256:…</c>.</summary>
    public string? Identity { get; init; }

    /// <summary>Why it could not be imported, or what differs.</summary>
    public string? Message { get; init; }
}

/// <summary>What importing an archive did (<c>POST /templates:import</c>).</summary>
/// <param name="Skills">The skills, in the archive's order.</param>
/// <param name="Templates">The templates, dependencies first.</param>
public sealed record ImportReport(IReadOnlyList<ImportEntry> Skills, IReadOnlyList<ImportEntry> Templates);

/// <summary>The names of an archive's parts and outcomes.</summary>
public static class TemplateArchiveFormat
{
    /// <summary>The archive's format, in its manifest.</summary>
    public const string Format = "prism.rag.templates/1";

    /// <summary>The archive's media type.</summary>
    public const string MediaType = "application/zip";

    /// <summary>The manifest's path.</summary>
    public const string Manifest = "manifest.json";

    /// <summary>An entry was created.</summary>
    public const string Created = "created";

    /// <summary>An entry with its identity was there.</summary>
    public const string Existed = "existed";

    /// <summary>An entry could not be imported.</summary>
    public const string Unresolved = "unresolved";

    /// <summary>The largest archive, in bytes.</summary>
    public const int MaximumBytes = 50 * 1024 * 1024;
}
