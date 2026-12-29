using System.Text.Json;

namespace Prism.Studio.TestSupport;

/// <summary>The evidence a requirement suite writes when it runs (T12.5): one JSON file for each requirement and suite, under
/// <c>PRISM_STUDIO_RECORDS</c>, or <c>TestResults/records</c> in the product's folder. The committed records in
/// <c>design/Prism-Studio/implementation/records/</c> quote it; the release check (T12.7) reads the files of the run it makes.</summary>
public static class RequirementEvidence
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>The folder the evidence is written to.</summary>
    public static string Folder
    {
        get
        {
            if (Environment.GetEnvironmentVariable("PRISM_STUDIO_RECORDS") is { Length: > 0 } configured)
            {
                return configured;
            }

            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? AppContext.BaseDirectory, "TestResults", "records");
        }
    }

    /// <summary>Writes what a suite measured or found for a requirement, with the time and the machine it ran on, and returns the file's path.</summary>
    public static string Write(string requirement, string suite, object evidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requirement);
        ArgumentException.ThrowIfNullOrWhiteSpace(suite);
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, $"{requirement}.{suite}.json");
        var record = new Dictionary<string, object?>
        {
            ["requirement"] = requirement,
            ["suite"] = suite,
            ["at"] = DateTimeOffset.UtcNow,
            ["machine"] = $"{Environment.OSVersion}; {Environment.ProcessorCount} processors",
            ["referenceEnvironment"] = Environment.GetEnvironmentVariable("PRISM_STUDIO_REFERENCE_ENV") == "1",
            ["evidence"] = evidence,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(record, Options) + "\n");
        return path;
    }
}
