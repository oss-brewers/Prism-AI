namespace Prism.Agents.Cli;

/// <summary>The command-line tool <c>prism-agents</c> (design 11, section 10; WP-3.11), callable in process: the tool's program calls it with the
/// console and the environment, and a test or a host may call it with writers of its own.</summary>
public static class PrismAgentsCli
{
    /// <summary>Exit code: the command succeeded.</summary>
    public const int Success = 0;

    /// <summary>Exit code: the command ran and failed, or found what it checks for wrong, such as a broken audit chain.</summary>
    public const int Failure = 1;

    /// <summary>Exit code: the command line is not valid: an unknown command or option, a missing or malformed value.</summary>
    public const int InvalidUsage = 2;

    /// <summary>Runs one command line.</summary>
    /// <param name="args">The arguments, without the program's name.</param>
    /// <param name="output">Where the command's result goes: text, or one JSON document with <c>--json</c>.</param>
    /// <param name="error">Where a failure and a usage error are told.</param>
    /// <param name="environment">The environment variables, which <c>config explain</c> reads as configuration and from which a connection may
    /// be taken; none when null.</param>
    /// <param name="ct">Cancels the command.</param>
    /// <returns>The exit code: <see cref="Success"/>, <see cref="Failure"/> or <see cref="InvalidUsage"/>.</returns>
    public static Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken ct = default) =>
        new CliHost(output, error, environment ?? new Dictionary<string, string?>(), TimeProvider.System, new PostgreSqlCliDatabase()).RunAsync(args, ct);
}
