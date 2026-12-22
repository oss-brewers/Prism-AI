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
        var result = new CliResult(exitCode, output.ToString(), error.ToString());
        if (exitCode == 0 && _transport is not null && commandLine.StartsWith("auth login", StringComparison.Ordinal))
        {
            await PersonalWorkspaceAsync();
        }

        return result;
    }

    // A new user's personal workspace follows from an event the outbox delivers (FR-ID-010), a moment after the user
    // exists; a command run before it arrives finds no workspace to act in. The runner waits for it after a login, as a
    // person at a terminal would never notice the moment.
    private Task PersonalWorkspaceAsync() =>
        PrismRag.Testing.Infrastructure.Eventually.BecomesTrueAsync(
            async () =>
            {
                var listed = await RunAsync("workspace list -o json");
                if (listed.ExitCode != 0)
                {
                    return false;
                }

                using var workspaces = System.Text.Json.JsonDocument.Parse(listed.Output);
                return workspaces.RootElement.EnumerateArray().Any(workspace => workspace.GetProperty("personal").GetBoolean());
            },
            "the personal workspace of the user who signed in is provisioned",
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);

    public void Dispose() => Directory.Delete(ConfigurationDirectory, recursive: true);

    // The test command lines quote nothing, so splitting on spaces is the shell's own split.
    private static string[] Split(string commandLine) => commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
