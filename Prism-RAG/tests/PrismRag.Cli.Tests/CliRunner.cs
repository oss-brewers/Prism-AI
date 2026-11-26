namespace PrismRag.Cli.Tests;

/// <summary>What one run of the CLI wrote and ended with.</summary>
internal sealed record CliResult(int ExitCode, string Output, string Error);

/// <summary>Runs the CLI in process, with a configuration folder of its own and, when given, a test server underneath.</summary>
internal sealed class CliRunner : IDisposable
{
    private readonly Func<HttpMessageHandler>? _transport;

    public CliRunner(Func<HttpMessageHandler>? transport = null, IReadOnlyDictionary<string, string>? variables = null)
    {
        _transport = transport;
        Variables = variables ?? new Dictionary<string, string>(StringComparer.Ordinal);
        ConfigurationDirectory = Directory.CreateTempSubdirectory("prismrag-cli-").FullName;
    }

    public string ConfigurationDirectory { get; }

    public IReadOnlyDictionary<string, string> Variables { get; }

    public string ExecutableDirectory { get; init; } = AppContext.BaseDirectory;

    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    public async Task<CliResult> RunAsync(string commandLine, string? input = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var reader = new StringReader(input ?? string.Empty);
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = reader,
            ConfigurationDirectory = ConfigurationDirectory,
            Variables = Variables,
            Transport = _transport,
            Interactive = false,
            ExecutableDirectory = ExecutableDirectory,
            WorkingDirectory = WorkingDirectory,
        };

        var exitCode = await CommandTree.RunAsync(Split(commandLine), environment, TestContext.Current.CancellationToken);
        return new CliResult(exitCode, output.ToString(), error.ToString());
    }

    public void Dispose() => Directory.Delete(ConfigurationDirectory, recursive: true);

    // The test command lines quote nothing, so splitting on spaces is the shell's own split.
    private static string[] Split(string commandLine) => commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
