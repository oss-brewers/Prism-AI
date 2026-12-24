using System.Globalization;
using Prism.Agents.Storage;

namespace Prism.Agents.Files;

/// <summary>The limits a file store applies to a write (design 10, section 15; ART-3): the media types, the size of a file, the total of a run's
/// files and of a tenant's, from <c>Prism:Agents:Files</c>. A store checks the media type before it reads, and the size while it streams, so that
/// an oversized write is cut off at the first chunk past its allowance, and removes what it wrote.</summary>
public sealed class FileLimits
{
    private const string Section = PrismAgentsOptions.SectionName + ":Files";

    private readonly FilesOptions _options;

    /// <summary>Creates the limits of a deployment.</summary>
    /// <param name="options">The settings.</param>
    public FileLimits(FilesOptions options) => _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>The default limits of <see cref="FilesOptions"/>: 64 MiB a file, 256 MiB a run, every media type.</summary>
    public static FileLimits Default { get; } = new(new FilesOptions());

    /// <summary>Whether the total of a tenant's files is limited, so that a store must count them before a write.</summary>
    public bool LimitsTenant => _options.MaxTenantBytes is not null;

    /// <summary>Refuses a media type that the settings do not allow.</summary>
    /// <param name="file">The file to write.</param>
    /// <exception cref="AgentException"><c>file.media_type_not_allowed</c>.</exception>
    public void CheckMediaType(NewFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!_options.Allows(file.MediaType))
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.FileMediaTypeNotAllowed,
                $"The media type '{file.MediaType}' of the file '{file.Name}' is not one that {Section}:AllowedMediaTypes allows."));
        }
    }

    /// <summary>How many bytes a file may hold: the least of the file's limit and what remains of its run's and its tenant's.</summary>
    /// <param name="file">The file to write.</param>
    /// <param name="runBytes">The bytes the run's files hold already; ignored for a file of no run.</param>
    /// <param name="tenantBytes">The bytes the tenant's files hold already; ignored when the tenant is not limited.</param>
    /// <returns>The allowance and the setting that sets it.</returns>
    public FileAllowance AllowanceFor(NewFile file, long runBytes, long tenantBytes)
    {
        ArgumentNullException.ThrowIfNull(file);
        var allowance = new FileAllowance(_options.MaxFileBytes, $"{Section}:MaxFileBytes");
        if (file.Run is not null && _options.MaxRunBytes - runBytes < allowance.Bytes)
        {
            allowance = new FileAllowance(Math.Max(0, _options.MaxRunBytes - runBytes), $"{Section}:MaxRunBytes");
        }

        if (_options.MaxTenantBytes is { } tenantLimit && tenantLimit - tenantBytes < allowance.Bytes)
        {
            allowance = new FileAllowance(Math.Max(0, tenantLimit - tenantBytes), $"{Section}:MaxTenantBytes");
        }

        return allowance;
    }
}

/// <summary>How many bytes a file may hold, and the setting that says so.</summary>
/// <param name="Bytes">The most bytes.</param>
/// <param name="Setting">The setting, such as <c>Prism:Agents:Files:MaxRunBytes</c>.</param>
public readonly record struct FileAllowance(long Bytes, string Setting)
{
    /// <summary>The error of a write that passed the allowance; it names the file and the setting, not the content.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The exception.</returns>
    public AgentException Exceeded(NewFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.FileLimitExceeded,
            string.Create(CultureInfo.InvariantCulture, $"The file '{file.Name}' passed {Bytes} bytes, which {Setting} allows; the write was cut off and removed.")));
    }
}
