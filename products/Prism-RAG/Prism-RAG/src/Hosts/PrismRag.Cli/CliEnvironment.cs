using System.Collections;

namespace PrismRag.Cli;

/// <summary>
/// What the CLI reads and writes outside itself: the console, its configuration folder, the environment and the
/// network. The process passes the real ones; a test passes its own, such as a test server's handler.
/// </summary>
internal sealed class CliEnvironment
{
    /// <summary>The variable that names another folder for the profiles.</summary>
    public const string ConfigurationDirectoryVariable = "PRISM_RAG_CONFIG_DIR";

    /// <summary>The variable that names the profile to use when <c>--profile</c> does not.</summary>
    public const string ProfileVariable = "PRISM_RAG_PROFILE";

    /// <summary>The variable that names the migrator executable for <c>admin migrate</c>.</summary>
    public const string MigratorVariable = "PRISM_RAG_MIGRATOR";

    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public required TextReader In { get; init; }

    /// <summary>The folder of <c>profiles.json</c>.</summary>
    public required string ConfigurationDirectory { get; init; }

    /// <summary>The folder <c>admin config explain</c> reads by default.</summary>
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>The environment variables.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Makes the handler that sends requests; the client's default when null.</summary>
    public Func<HttpMessageHandler>? Transport { get; init; }

    /// <summary>Whether a person is at the terminal to answer a prompt.</summary>
    public bool Interactive { get; init; }

    /// <summary>The folder of the CLI's own executable, where <c>admin migrate</c> looks for the migrator.</summary>
    public string ExecutableDirectory { get; init; } = AppContext.BaseDirectory;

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
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "prism-rag"),
            Variables = variables,
            Interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected,
        };
    }

    public string? Variable(string name) => Variables.TryGetValue(name, out var value) && value.Length > 0 ? value : null;
}
