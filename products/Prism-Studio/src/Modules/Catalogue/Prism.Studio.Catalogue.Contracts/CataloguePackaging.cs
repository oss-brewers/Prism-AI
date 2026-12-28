using System.Text.Json;

namespace Prism.Studio.Catalogue;

/// <summary>A file a catalogue item carries in a package: a skill's.</summary>
/// <param name="Path">The path under the item's folder.</param>
/// <param name="Content">The bytes.</param>
public sealed record CataloguePackageFile(string Path, ReadOnlyMemory<byte> Content);

/// <summary>A catalogue item as a solution package holds it (T12.1; design 04, section 10): its kind and slug and its definition, which holds the
/// names of the credentials and secrets it reads and never a value.</summary>
/// <param name="Kind"><c>tool</c>, <c>mcp-server</c>, <c>skill</c>, <c>prompt</c>, <c>guardrail</c> or <c>sandbox</c>.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Definition">What it is, in the package's form for the kind.</param>
public sealed record CataloguePackageItem(string Kind, string Slug, JsonElement Definition)
{
    /// <summary>A skill's files.</summary>
    public IReadOnlyList<CataloguePackageFile> Files { get; init; } = [];

    /// <summary>The names of the credentials and secrets it reads.</summary>
    public IReadOnlyList<string> Credentials { get; init; } = [];

    /// <summary>A tool's source kind, which the target must offer.</summary>
    public string? ToolSource { get; init; }

    /// <summary>A guardrail choice's guardrail, which the target must offer.</summary>
    public string? Guardrail { get; init; }
}

/// <summary>What an import of catalogue items did.</summary>
/// <param name="Created">The items made, as <c>kind:slug</c>.</param>
/// <param name="Kept">The items the workspace had already under the same slug, which it keeps, as <c>kind:slug</c>.</param>
public sealed record CatalogueImportOutcome(IReadOnlyList<string> Created, IReadOnlyList<string> Kept);

/// <summary>The catalogue's part of a solution's or a workspace's package (T12.1): its items read without secrets, and written into the workspace
/// of the request with the credentials' names mapped.</summary>
public interface ICataloguePackaging
{
    /// <summary>The items named, as <c>kind</c> and <c>slug</c>, that exist and are not built in; every item of the workspace that is not built in
    /// when <paramref name="only"/> is null.</summary>
    ValueTask<IReadOnlyList<CataloguePackageItem>> ExportAsync(IReadOnlyCollection<(string Kind, string Slug)>? only, CancellationToken ct);

    /// <summary>The kinds of tool source the deployment offers.</summary>
    IReadOnlySet<string> ToolSources();

    /// <summary>The guardrails the deployment offers.</summary>
    IReadOnlySet<string> Guardrails();

    /// <summary>Writes the items into the workspace of the request, an item whose slug the workspace has already kept as it is; a credential's or
    /// a secret's name is replaced by the mapping's when it has one.</summary>
    ValueTask<Result<CatalogueImportOutcome>> ImportAsync(IReadOnlyList<CataloguePackageItem> items, IReadOnlyDictionary<string, string> credentials, CancellationToken ct);
}
