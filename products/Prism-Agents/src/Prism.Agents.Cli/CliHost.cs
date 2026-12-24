using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Prism.Agents.Cli;

/// <summary>What a command produced: its exit code, its result as JSON, and the same as lines of text.</summary>
internal sealed record CliResult(int ExitCode, JsonObject Json, IReadOnlyList<string> Text);

/// <summary>The tool's shared parts (WP-3.11, <c>CliHost</c>): the commands, the parsing of a command line against its command, the exit codes
/// (0 success, 1 failure, 2 invalid usage), output as text or as one JSON document (<c>--json</c>), and no secret in any output: a connection
/// string is never printed, and a password in a message is masked.</summary>
internal sealed partial class CliHost(TextWriter output, TextWriter error, IReadOnlyDictionary<string, string?> environment, TimeProvider time, ICliDatabase database)
{
    /// <summary>The environment variable that holds a connection string when <c>--connection</c> is not given.</summary>
    public const string ConnectionVariable = "PRISM_AGENTS_CONNECTION";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public TextWriter Output => output;

    public IReadOnlyDictionary<string, string?> Environment => environment;

    public TimeProvider Time => time;

    public ICliDatabase Database => database;

    /// <summary>How a host's composition is loaded, for the commands that compose a container (WP-8.5).</summary>
    public ICompositionLoader Loader { get; init; } = new AssemblyCompositionLoader();

    /// <summary>Every command, in the order help lists them.</summary>
    public static IReadOnlyList<CliCommand> Commands { get; } =
    [
        MigrateCommand.Command,
        AuditCommands.Verify,
        AuditCommands.Export,
        AuditCommands.Purge,
        RetentionCommand.Command,
        ContentRekeyCommand.Command,
        ConfigExplainCommand.Command,
        TraceCommand.Command,
        SandboxProbeCommand.Command,
        AgentsListCommand.List,
        AgentsListCommand.RunsVersions,
        .. TenantsCommands.All,
        EvalCommand.Command,
    ];

    /// <summary>The options every command takes.</summary>
    public static IReadOnlyList<CliOption> Common { get; } =
    [
        new("json", "Prints the result as one JSON document.", TakesValue: false),
        new("help", "Prints the command's help.", TakesValue: false),
    ];

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        var json = args.Contains("--json", StringComparer.Ordinal);
        var rest = args.Where(a => a is not "--json").ToList();
        if (rest.Count == 0 || rest[0] is "help" or "--help" or "-h")
        {
            await output.WriteLineAsync(Help(rest.Skip(1).ToList()).AsMemory(), ct);
            return rest.Count == 0 ? PrismAgentsCli.InvalidUsage : PrismAgentsCli.Success;
        }

        var command = Commands.FirstOrDefault(c => StartsWith(rest, c.Words));
        if (command is null)
        {
            await error.WriteLineAsync($"'{string.Join(' ', rest.TakeWhile(a => !a.StartsWith('-')))}' is not a command of prism-agents. Run prism-agents --help for the list.".AsMemory(), ct);
            return PrismAgentsCli.InvalidUsage;
        }

        var tokens = rest.Skip(command.Words.Split(' ').Length).ToList();
        if (tokens.Contains("--help", StringComparer.Ordinal) || tokens.Contains("-h", StringComparer.Ordinal))
        {
            await output.WriteLineAsync(Help(command).AsMemory(), ct);
            return PrismAgentsCli.Success;
        }

        CliResult result;
        try
        {
            result = await command.Run(this, CliArguments.Parse(command, tokens), ct);
        }
        catch (CliUsageException e)
        {
            await error.WriteLineAsync(Scrub(e.Message).AsMemory(), ct);
            return PrismAgentsCli.InvalidUsage;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = Scrub($"prism-agents {command.Words} failed: {e.Message}");
            if (json)
            {
                await output.WriteLineAsync(new JsonObject { ["command"] = command.Words, ["succeeded"] = false, ["error"] = message }.ToJsonString(Indented).AsMemory(), ct);
            }

            await error.WriteLineAsync(message.AsMemory(), ct);
            return PrismAgentsCli.Failure;
        }

        if (json)
        {
            result.Json["command"] = command.Words;
            result.Json["succeeded"] = result.ExitCode == PrismAgentsCli.Success;
            await output.WriteLineAsync(Scrub(result.Json.ToJsonString(Indented)).AsMemory(), ct);
        }
        else
        {
            foreach (var line in result.Text)
            {
                await output.WriteLineAsync(Scrub(line).AsMemory(), ct);
            }
        }

        return result.ExitCode;
    }

    /// <summary>The connection a command uses: <c>--connection</c>, or the environment variable <see cref="ConnectionVariable"/>.</summary>
    /// <exception cref="CliUsageException">Neither is given.</exception>
    public string Connection(CliArguments arguments, string role) =>
        arguments.Value("connection") ?? (environment.TryGetValue(ConnectionVariable, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null)
        ?? throw new CliUsageException($"'--connection' is required: {role}. It may also be given in the environment variable {ConnectionVariable}, which keeps it out of the process list.");

    /// <summary>Masks the value of every password, secret, token or key in a text, as a connection string or a message would carry it.</summary>
    public static string Scrub(string text) => SecretPair().Replace(text, m => m.Groups["name"].Value + "=***");

    [GeneratedRegex(@"(?<name>\b(password|pwd|secret|token|api[_ ]?key|access[_ ]?key))\s*=\s*(""[^""]*""|'[^']*'|[^;\s,""]*)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretPair();

    private static bool StartsWith(List<string> args, string words)
    {
        var parts = words.Split(' ');
        return args.Count >= parts.Length && parts.Select((p, i) => string.Equals(args[i], p, StringComparison.Ordinal)).All(b => b);
    }

    private static string Help(IReadOnlyList<string> words) =>
        Commands.FirstOrDefault(c => StartsWith([.. words], c.Words)) is { } command ? Help(command) : Overview();

    private static string Overview()
    {
        var lines = new List<string>
        {
            "prism-agents: the command-line tool of Prism-Agents.",
            string.Empty,
            "Usage: prism-agents <command> [options] [--json]",
            string.Empty,
            "Commands:",
        };
        var width = Commands.Max(c => c.Words.Length);
        lines.AddRange(Commands.Select(c => $"  {c.Words.PadRight(width)}  {c.Summary}"));
        lines.Add(string.Empty);
        lines.Add("Exit codes: 0 success, 1 failure, 2 invalid usage. Run prism-agents <command> --help for a command's options.");
        lines.Add($"A connection string may be given in the environment variable {ConnectionVariable} instead of --connection.");
        return string.Join(System.Environment.NewLine, lines);
    }

    private static string Help(CliCommand command)
    {
        var options = command.Options.Concat(Common).ToList();
        var width = options.Max(o => o.Name.Length + (o.TakesValue ? 8 : 0));
        return string.Join(System.Environment.NewLine, new[] { $"prism-agents {command.Words}: {command.Summary}", string.Empty, "Options:" }
            .Concat(options.Select(o => $"  {("--" + o.Name + (o.TakesValue ? " <value>" : string.Empty)).PadRight(width + 2)}  {o.Help}")));
    }
}
