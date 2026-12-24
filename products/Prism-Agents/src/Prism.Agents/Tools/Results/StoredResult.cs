using System.Globalization;

namespace Prism.Agents.Tools.Results;

/// <summary>A result written to the file store (design 06, section 5; design 02, section 4.5): the file, which the journal keeps in
/// <c>result_file_id</c>, its size and its media type. The file is the run's tenant's, as every file of the store is, and is readable by that
/// tenant alone.</summary>
/// <param name="File">The file.</param>
/// <param name="Bytes">Its size.</param>
/// <param name="MediaType">Its media type.</param>
internal sealed record StoredResult(FileId File, long Bytes, string MediaType)
{
    /// <summary>The line the model reads for a result that was over its limit: the file, its size, and how to read more.</summary>
    /// <param name="limit">The limit.</param>
    /// <returns>The line.</returns>
    public string Overflow(int limit) => string.Create(CultureInfo.InvariantCulture,
        $"[The result was {Bytes} bytes, over the limit of {limit}; the part above is its start. The whole result is stored as the file {File} ({MediaType}), which a file tool can read.]");

    /// <summary>The line the model reads for a binary result, which is never inlined.</summary>
    /// <returns>The line.</returns>
    public string Binary() => string.Create(CultureInfo.InvariantCulture,
        $"[The tool returned binary content of {Bytes} bytes ({MediaType}). It is stored as the file {File}, and is not shown here.]");
}
