using System.Security.Cryptography;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox;

/// <summary>A file that was not copied, and why: the limit it would pass, or the check it failed.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Reason">Why it was not copied.</param>
/// <param name="Limit">The limit of <see cref="SandboxLimits"/> it would pass, such as <c>ExecutionFiles</c>; null for another reason.</param>
internal sealed record SandboxFileRefusal(string Name, string Reason, string? Limit = null);

/// <summary>What a copy between the file store and a sandbox did.</summary>
/// <param name="Files">The files copied: into the sandbox, the store's records under the names they were given there; out of it, the records stored.</param>
/// <param name="Names">The name each file has in the sandbox, in the order of <paramref name="Files"/>.</param>
/// <param name="Refused">The files not copied, and why.</param>
internal sealed record SandboxFileTransferResult(IReadOnlyList<FileRecord> Files, IReadOnlyList<string> Names, IReadOnlyList<SandboxFileRefusal> Refused);

/// <summary>Carries files between the file store and a sandbox (design 10, sections 6 and 15; SBX-7, ART-1): a run's or a session's files go in
/// under names with every separator removed, since a file's name is a label and never a path; what a program left in the work folder comes out
/// as files of the run, with <see cref="FileOrigin.Sandbox"/>. The limits of one execution apply on both sides: the size of a file, the bytes
/// and the number of files; a file past one is refused and named, and the rest are copied. A name a sandbox reports that is not a relative path
/// of plain segments is refused, and a provider copies no link or folder out (<see cref="ISandbox.CopyOutAsync"/>). The store applies its own
/// limits as it writes (<c>Prism:Agents:Files</c>).</summary>
internal sealed class SandboxFileTransfer(IFileStore files, TimeProvider time)
{
    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".log"] = "text/plain",
        [".md"] = "text/markdown",
        [".csv"] = "text/csv",
        [".tsv"] = "text/tab-separated-values",
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".yaml"] = "application/yaml",
        [".yml"] = "application/yaml",
        [".py"] = "text/x-python",
        [".js"] = "text/javascript",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".zip"] = "application/zip",
        [".parquet"] = "application/vnd.apache.parquet",
    };

    /// <summary>The name a file of the store is given in a sandbox: its label with every separator and control character removed, never empty,
    /// <c>.</c> or <c>..</c>, and at most 255 characters.</summary>
    /// <param name="label">The file's name in the store.</param>
    /// <returns>The name.</returns>
    public static string SafeName(string? label)
    {
        var kept = new string([.. (label ?? string.Empty).Where(c => c is not ('/' or '\\' or ':') && !char.IsControl(c))]).Trim();
        kept = kept.TrimStart('.');
        return kept.Length == 0 ? "file" : kept.Length > 255 ? kept[..255] : kept;
    }

    /// <summary>The media type of a file by its extension; <c>application/octet-stream</c> when unknown.</summary>
    /// <param name="name">The file's name.</param>
    /// <returns>The media type.</returns>
    public static string MediaTypeOf(string name) => MediaTypes.TryGetValue(Path.GetExtension(name), out var type) ? type : "application/octet-stream";

    /// <summary>Copies files of the tenant's store into a sandbox's work folder, within the limits of one execution.</summary>
    /// <param name="tenant">The tenant, whose files alone are found.</param>
    /// <param name="sandbox">The sandbox.</param>
    /// <param name="fileIds">The files.</param>
    /// <param name="limits">The limits of the sandbox.</param>
    /// <param name="ct">Cancels the copy.</param>
    /// <returns>The files copied, with their names in the sandbox, and those refused.</returns>
    public async ValueTask<SandboxFileTransferResult> CopyInAsync(TenantId tenant, ISandbox sandbox, IReadOnlyList<FileId> fileIds, SandboxLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(fileIds);
        ArgumentNullException.ThrowIfNull(limits);
        var (copied, names, refused) = (new List<FileRecord>(), new List<string>(), new List<SandboxFileRefusal>());
        var used = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var id in fileIds.Distinct())
        {
            var record = await files.GetAsync(tenant, id, ct).ConfigureAwait(false);
            if (record is null)
            {
                refused.Add(new SandboxFileRefusal(id.ToString(), "The tenant has no such file."));
                continue;
            }

            if (Refusal(record.Name, record.SizeBytes, copied.Count, bytes, limits) is { } refusal)
            {
                refused.Add(refusal);
                continue;
            }

            var name = Unique(SafeName(record.Name), used);
            var content = await files.OpenReadAsync(tenant, id, ct).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                await sandbox.CopyInAsync(name, content, record.SizeBytes, ct).ConfigureAwait(false);
            }

            used.Add(name);
            copied.Add(record);
            names.Add(name);
            bytes += record.SizeBytes;
        }

        return new SandboxFileTransferResult(copied, names, refused);
    }

    /// <summary>Stores the files a program left in the work folder as files of the run, within the limits of one execution; a file the session
    /// stored before with the same content is not stored again.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="sandbox">The sandbox.</param>
    /// <param name="run">The run the files belong to.</param>
    /// <param name="session">The session.</param>
    /// <param name="limits">The limits of the sandbox.</param>
    /// <param name="stored">The SHA-256 of each file the session stored before, by its name in the sandbox; none when null.</param>
    /// <param name="ct">Cancels the copy.</param>
    /// <returns>The records stored, with their names in the sandbox, and the files refused.</returns>
    public async ValueTask<SandboxFileTransferResult> StoreOutputAsync(TenantId tenant, ISandbox sandbox, RunId run, SessionId session, SandboxLimits limits,
        IReadOnlyDictionary<string, string>? stored, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(limits);
        var (written, names, refused) = (new List<FileRecord>(), new List<string>(), new List<SandboxFileRefusal>());
        long bytes = 0;
        var count = 0;
        foreach (var file in (await sandbox.ListOutputAsync(ct).ConfigureAwait(false)).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (!IsRelativePath(file.Name))
            {
                refused.Add(new SandboxFileRefusal(file.Name, "The name leaves the work folder or is not a relative path of plain segments."));
                continue;
            }

            if (Refusal(file.Name, file.Length, count, bytes, limits) is { } refusal)
            {
                refused.Add(refusal);
                continue;
            }

            count++;
            bytes += file.Length;
            using var content = new MemoryStream();
            var source = await sandbox.CopyOutAsync(file.Name, ct).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                await source.CopyToAsync(content, ct).ConfigureAwait(false);
            }

            var sha = Convert.ToHexStringLower(SHA256.HashData(content.GetBuffer().AsSpan(0, (int)content.Length)));
            if (stored is not null && stored.TryGetValue(file.Name, out var earlier) && string.Equals(earlier, sha, StringComparison.Ordinal))
            {
                continue;
            }

            content.Position = 0;
            var record = await files.WriteAsync(tenant, new NewFile
            {
                Name = file.Name,
                MediaType = MediaTypeOf(file.Name),
                Run = run,
                Session = session,
                Origin = FileOrigin.Sandbox,
                CreatedAt = time.GetUtcNow(),
            }, content, ct).ConfigureAwait(false);
            written.Add(record);
            names.Add(file.Name);
        }

        return new SandboxFileTransferResult(written, names, refused);
    }

    // The limit a file would pass, after the files already counted: the size of one file, the number of files, the bytes of one execution.
    private static SandboxFileRefusal? Refusal(string name, long length, int count, long bytes, SandboxLimits limits)
    {
        if (length > limits.FileBytes)
        {
            return new(name, $"It is {length} bytes, above the limit of {limits.FileBytes} bytes a file.", nameof(SandboxLimits.FileBytes));
        }

        if (count + 1 > limits.ExecutionFiles)
        {
            return new(name, $"It would be file {count + 1}, above the limit of {limits.ExecutionFiles} files an execution.", nameof(SandboxLimits.ExecutionFiles));
        }

        return bytes + length > limits.ExecutionFileBytes
            ? new(name, $"It would bring the files of the execution to {bytes + length} bytes, above the limit of {limits.ExecutionFileBytes}.", nameof(SandboxLimits.ExecutionFileBytes))
            : null;
    }

    private static bool IsRelativePath(string name) =>
        !string.IsNullOrEmpty(name) && name[0] != '/' && !name.Contains('\\', StringComparison.Ordinal) && !name.Any(char.IsControl)
        && name.Split('/').All(s => s.Length is > 0 and <= 255 && s is not ("." or ".."));

    private static string Unique(string name, HashSet<string> used)
    {
        if (!used.Contains(name))
        {
            return name;
        }

        var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem}-{i}{extension}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
