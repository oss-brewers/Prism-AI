using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests;

/// <summary>A Compose file with its overlays and profiles, as an operator would start it.</summary>
/// <param name="Name">How the tests name it.</param>
/// <param name="Folder">The profile's folder under <c>deploy/compose</c>.</param>
/// <param name="Files">The Compose file and its overlays, in the order they are laid.</param>
/// <param name="Profiles">The Compose profiles switched on.</param>
public sealed record ComposeConfiguration(string Name, string Folder, IReadOnlyList<string> Files, IReadOnlyList<string> Profiles)
{
    /// <summary>The optional profiles of the Standard profile (implementation document 13, section 4.1).</summary>
    public static IReadOnlyList<string> StandardProfiles { get; } = ["layout", "qdrant", "s3", "valkey", "nats", "sandbox", "observability", "ollama"];

    /// <summary>
    /// Every file and profile combination: the development dependencies alone and with their profiles; the Minimal
    /// profile; the Standard profile alone, with each optional profile, and with all of them, each bare and under the proxy
    /// overlay; the air-gapped overlay over the proxy overlay with every profile; and the Minimal and Standard profiles
    /// with the backup overlay and its service (WP-9.12).
    /// </summary>
    public static IReadOnlyList<ComposeConfiguration> All { get; } =
    [
        new("dev", "dev", ["compose.yaml"], []),
        new("dev with every profile", "dev", ["compose.yaml"], ["qdrant", "valkey", "nats"]),
        new("minimal", "minimal", ["compose.yaml"], []),
        new("standard", "standard", ["compose.yaml"], []),
        .. StandardProfiles.Select(profile => new ComposeConfiguration($"standard with {profile}", "standard", ["compose.yaml"], [profile])),
        new("standard with every profile", "standard", ["compose.yaml"], StandardProfiles),
        new("standard behind the proxy", "standard", ["compose.yaml", "compose.proxy.yaml"], []),
        .. StandardProfiles.Select(profile => new ComposeConfiguration($"standard behind the proxy with {profile}", "standard", ["compose.yaml", "compose.proxy.yaml"], [profile])),
        new("standard behind the proxy with every profile", "standard", ["compose.yaml", "compose.proxy.yaml"], StandardProfiles),
        new("standard air-gapped with every profile", "standard", ["compose.yaml", "compose.proxy.yaml", "compose.airgap.yaml"], StandardProfiles),
        new("minimal with backups", "minimal", ["compose.yaml", BackupOverlay], ["backup"]),
        new("standard with backups", "standard", ["compose.yaml", BackupOverlay], ["backup"]),
    ];

    /// <summary>The backup overlay of <c>deploy/backup</c> (WP-9.12), from a profile's folder.</summary>
    public const string BackupOverlay = "../../backup/compose.backup.yaml";

    /// <summary>The names of <see cref="All"/>, as theory data.</summary>
    public static TheoryData<string> Names => [.. All.Select(configuration => configuration.Name)];

    public static ComposeConfiguration Named(string name) => All.Single(configuration => configuration.Name == name);

    public override string ToString() => Name;
}

/// <summary>
/// The Compose files of <c>deploy/compose</c>, as written and as <c>docker compose config</c> resolves them: with the
/// values of each folder's <c>.env.example</c>, so that a developer's own <c>.env</c> changes nothing, and the values an
/// operator must give (a placeholder for the development password, a folder for the offline model bundle).
/// </summary>
public static partial class Compose
{
    /// <summary>The values the tests give for what an operator must set, which <c>.env.example</c> leaves empty.</summary>
    public static IReadOnlyDictionary<string, string> OperatorValues { get; } = new Dictionary<string, string>
    {
        ["DEV_POSTGRES_PASSWORD"] = "placeholder-not-a-credential",
        ["PRISMRAG_MODEL_BUNDLE"] = "/srv/prismrag/model-bundle",
    };

    private static readonly ConcurrentDictionary<string, Lazy<Task<(int ExitCode, string Output)>>> _resolved = new(StringComparer.Ordinal);

    private static readonly Lazy<bool> _docker = new(() =>
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("docker", "compose version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });

            // Every test of the Compose files reads this one answer, and Docker that has just started can take half a
            // minute to give it on a busy machine (D-R1-89).
            return process!.WaitForExit(TimeSpan.FromMinutes(3))
                ? process.ExitCode == 0
                : throw new TimeoutException("'docker compose version' did not answer within three minutes.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    });

    /// <summary>The folder <c>deploy/compose</c> of this source tree.</summary>
    public static string Root { get; } = Path.Combine(Repository.SolutionRoot, "deploy", "compose");

    /// <summary>True when <c>docker compose</c> can be run here.</summary>
    public static bool DockerAvailable => _docker.Value;

    /// <summary>The text of a file of a profile's folder.</summary>
    public static string Text(string folder, string file) => File.ReadAllText(Path.Combine(Root, folder, file));

    /// <summary>The Compose files of a folder: its <c>compose*.yaml</c>.</summary>
    public static IReadOnlyList<string> Files(string folder) =>
        [.. Directory.EnumerateFiles(Path.Combine(Root, folder), "compose*.yaml").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    /// <summary>The variables a file interpolates, <c>${NAME…}</c>, with the default each gives, if any.</summary>
    public static IEnumerable<(string Name, string? Default, bool Required)> Interpolations(string text) =>
        Interpolation().Matches(text).Select(match => (
            match.Groups["name"].Value,
            match.Groups["op"].Value is ":-" or "-" ? match.Groups["rest"].Value : null,
            match.Groups["op"].Value is ":?" or "?"));

    /// <summary>The variables an <c>.env.example</c> lists, set or commented out, with their values.</summary>
    public static IReadOnlyDictionary<string, string> Example(string folder) =>
        ExampleLine().Matches(Text(folder, ".env.example"))
            .GroupBy(match => match.Groups["name"].Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Groups["value"].Value.Trim(), StringComparer.Ordinal);

    /// <summary>Runs <c>docker compose config</c> on a configuration: its exit code and what it printed.</summary>
    public static Task<(int ExitCode, string Output)> ConfigAsync(ComposeConfiguration configuration) =>
        _resolved.GetOrAdd(configuration.Name, _ => new Lazy<Task<(int, string)>>(() => RunConfigAsync(configuration))).Value;

    /// <summary>The configuration as <c>docker compose config</c> resolves it.</summary>
    public static async Task<JsonElement> ResolvedAsync(ComposeConfiguration configuration)
    {
        var (exitCode, output) = await ConfigAsync(configuration);
        exitCode.Should().Be(0, output);
        return JsonDocument.Parse(output).RootElement.Clone();
    }

    private static async Task<(int, string)> RunConfigAsync(ComposeConfiguration configuration)
    {
        var folder = Path.Combine(Root, configuration.Folder);
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = folder };
        foreach (var argument in new[] { "compose", "--project-directory", folder, "--env-file", Path.Combine(folder, ".env.example") }
            .Concat(configuration.Files.SelectMany(file => new[] { "-f", Path.Combine(folder, file) }))
            .Concat(configuration.Profiles.SelectMany(profile => new[] { "--profile", profile }))
            .Concat(["config", "--format", "json"]))
        {
            start.ArgumentList.Add(argument);
        }

        // The profiles named on the command line only; COMPOSE_PROFILES of .env.example would add its own.
        start.Environment["COMPOSE_PROFILES"] = string.Join(',', configuration.Profiles);
        foreach (var (name, value) in OperatorValues)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, process.ExitCode == 0 ? await output : await output + await error);
    }

    [GeneratedRegex(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?:(?<op>:-|-|:\?|\?|:\+|\+)(?<rest>[^}]*))?\}")]
    private static partial Regex Interpolation();

    [GeneratedRegex(@"^[ \t]*#?[ \t]*(?<name>[A-Z][A-Z0-9_]*)=(?<value>.*)$", RegexOptions.Multiline)]
    private static partial Regex ExampleLine();
}

/// <summary>Where this source tree is.</summary>
public static class Repository
{
    /// <summary>The folder of <c>PrismRag.slnx</c>.</summary>
    public static string SolutionRoot { get; } = Find();

    private static string Find()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found above the test assembly.");
    }
}
