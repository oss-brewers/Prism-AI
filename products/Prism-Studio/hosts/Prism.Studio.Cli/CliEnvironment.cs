using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Studio.Cli;

/// <summary>What the command line reads and writes outside itself: the console, its configuration folder, the environment and the network. The
/// process passes the real ones; a test passes its own.</summary>
internal sealed class CliEnvironment
{
    /// <summary>The variable that names another folder for the profiles.</summary>
    public const string ConfigurationDirectoryVariable = "PRISM_STUDIO_CONFIG_DIR";

    /// <summary>The variable that names the profile to use when <c>--profile</c> does not.</summary>
    public const string ProfileVariable = "PRISM_STUDIO_PROFILE";

    /// <summary>The variable that holds the key a pipeline calls with: it wins over the profile's.</summary>
    public const string KeyVariable = "PRISM_STUDIO_KEY";

    /// <summary>The variable that names the deployment, for a pipeline without a profile.</summary>
    public const string ServerVariable = "PRISM_STUDIO_SERVER";

    /// <summary>The variable that names the workspace, for a pipeline without a profile.</summary>
    public const string WorkspaceVariable = "PRISM_STUDIO_WORKSPACE";

    /// <summary>The variable that names the migrator's executable for <c>migrate</c>.</summary>
    public const string MigratorVariable = "PRISM_STUDIO_MIGRATOR";

    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public required TextReader In { get; init; }

    /// <summary>The folder of <c>profiles.json</c>.</summary>
    public required string ConfigurationDirectory { get; init; }

    /// <summary>The folder relative paths are read from.</summary>
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>The environment variables.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Makes the handler that sends requests; the platform's when null.</summary>
    public Func<HttpMessageHandler>? Transport { get; init; }

    /// <summary>Whether a person is at the terminal to answer a prompt.</summary>
    public bool Interactive { get; init; }

    /// <summary>The folder of the command line's own executable, where <c>migrate</c> looks for the migrator.</summary>
    public string ExecutableDirectory { get; init; } = AppContext.BaseDirectory;

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How long <c>eval run --wait</c> waits between two looks.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The environment of this process.</summary>
    public static CliEnvironment FromProcess()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return new CliEnvironment
        {
            Out = Console.Out,
            Error = Console.Error,
            In = Console.In,
            ConfigurationDirectory = variables.TryGetValue(ConfigurationDirectoryVariable, out var configured) && configured.Length > 0
                ? configured
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "prism-studio"),
            Variables = variables,
            Interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected,
        };
    }

    public string? Variable(string name) => Variables.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    /// <summary>A path the command line was given, from the working folder.</summary>
    public string PathOf(string path) => Path.IsPathRooted(path) ? path : Path.Combine(WorkingDirectory, path);
}

/// <summary>A deployment the command line talks to, the workspace it acts in, and the key it calls with.</summary>
internal sealed class Profile
{
    /// <summary>The deployment's address.</summary>
    public Uri? Server { get; set; }

    /// <summary>The workspace.</summary>
    public string? Workspace { get; set; }

    /// <summary>The key, sent as <c>Authorization: Bearer</c>.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>The profiles, and which one is used when none is named.</summary>
internal sealed class ProfileDocument
{
    public string? Current { get; set; }

    public Dictionary<string, Profile> Profiles { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Keeps the profiles in <c>profiles.json</c> in the configuration folder. The file holds keys, so on Linux and macOS only its owner may
/// read it; on Windows the folder is in the user's own profile.</summary>
internal sealed class ProfileStore(string directory)
{
    public const string DefaultProfile = "default";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Path { get; } = System.IO.Path.Combine(directory, "profiles.json");

    public ProfileDocument Load()
    {
        if (!File.Exists(Path))
        {
            return new ProfileDocument();
        }

        using var stream = File.OpenRead(Path);
        return JsonSerializer.Deserialize<ProfileDocument>(stream, Json) ?? new ProfileDocument();
    }

    public void Save(ProfileDocument document)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            JsonSerializer.Serialize(stream, document, Json);
        }

        File.Move(temporary, Path, overwrite: true);
    }
}

/// <summary>How a command writes its result: lines for a person, or one JSON document for a program.</summary>
internal enum OutputFormat
{
    /// <summary>Lines for a person.</summary>
    Text,

    /// <summary>One JSON document on standard output.</summary>
    Json,
}

/// <summary>Writes a command's result in the format asked for, and its messages to standard error, so that a message never mixes with a result.</summary>
internal sealed class CliOutput(CliEnvironment environment, OutputFormat format)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public OutputFormat Format { get; } = format;

    /// <summary>Writes a result: its JSON, or the lines for a person.</summary>
    public void Result(object data, params string[] lines)
    {
        if (Format == OutputFormat.Json)
        {
            environment.Out.WriteLine(data is JsonElement element ? JsonSerializer.Serialize(element, Json) : JsonSerializer.Serialize(data, Json));
            return;
        }

        foreach (var line in lines)
        {
            environment.Out.WriteLine(line);
        }
    }

    /// <summary>Writes a message for a person to standard error.</summary>
    public void Message(string message) => environment.Error.WriteLine(message);
}
