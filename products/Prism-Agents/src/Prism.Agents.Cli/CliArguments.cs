using System.Globalization;

namespace Prism.Agents.Cli;

/// <summary>An option of a command: its name without the dashes, whether it takes a value, and what it is for.</summary>
internal sealed record CliOption(string Name, string Help, bool TakesValue = true, bool Repeatable = false);

/// <summary>A command: its words, what it does, and its options. <see cref="Positional"/> names the option that a word after the command's words
/// gives, such as the run of <c>trace &lt;run&gt;</c> (WP-8.5).</summary>
internal sealed record CliCommand(string Words, string Summary, IReadOnlyList<CliOption> Options, Func<CliHost, CliArguments, CancellationToken, Task<CliResult>> Run)
{
    public string? Positional { get; init; }
}

/// <summary>A usage error: exits with <see cref="PrismAgentsCli.InvalidUsage"/>.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>The options a command line gave, checked against its command.</summary>
internal sealed class CliArguments
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);

    /// <summary>Parses the tokens after the command's words.</summary>
    /// <exception cref="CliUsageException">An unknown option, an option without its value, a repeated option that does not repeat, or a stray word.</exception>
    public static CliArguments Parse(CliCommand command, IEnumerable<string> tokens)
    {
        var arguments = new CliArguments();
        using var token = tokens.GetEnumerator();
        while (token.MoveNext())
        {
            var text = token.Current;
            if (command.Positional is { } positional && !text.StartsWith("--", StringComparison.Ordinal) && !arguments._values.ContainsKey(positional))
            {
                arguments._values[positional] = [text];
                continue;
            }

            if (!text.StartsWith("--", StringComparison.Ordinal) || text.Length == 2)
            {
                throw new CliUsageException($"'{text}' is not an option of '{command.Words}'. Options start with --; see prism-agents {command.Words} --help.");
            }

            var name = text[2..];
            string? inline = null;
            if (name.IndexOf('=', StringComparison.Ordinal) is var equals and > 0)
            {
                inline = name[(equals + 1)..];
                name = name[..equals];
            }

            var option = command.Options.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.Ordinal))
                ?? throw new CliUsageException($"'--{name}' is not an option of '{command.Words}'. See prism-agents {command.Words} --help.");
            string value;
            if (!option.TakesValue)
            {
                value = inline ?? "true";
            }
            else if (inline is not null)
            {
                value = inline;
            }
            else if (token.MoveNext() && !token.Current.StartsWith("--", StringComparison.Ordinal))
            {
                value = token.Current;
            }
            else
            {
                throw new CliUsageException($"'--{name}' needs a value: {option.Help}");
            }

            if (arguments._values.TryGetValue(name, out var values))
            {
                if (!option.Repeatable)
                {
                    throw new CliUsageException($"'--{name}' is given twice.");
                }

                values.Add(value);
            }
            else
            {
                arguments._values[name] = [value];
            }
        }

        return arguments;
    }

    /// <summary>Whether a flag or an option was given.</summary>
    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>The value of an option, or null.</summary>
    public string? Value(string name) => _values.TryGetValue(name, out var values) ? values[^1] : null;

    /// <summary>Every value of a repeatable option, in order.</summary>
    public IReadOnlyList<string> Values(string name) => _values.TryGetValue(name, out var values) ? values : [];

    /// <summary>The value of an option that the command needs.</summary>
    /// <exception cref="CliUsageException">It was not given.</exception>
    public string Required(string name, string why) => Value(name) ?? throw new CliUsageException($"'--{name}' is required: {why}");

    /// <summary>The value of an option as a whole number of at least <paramref name="minimum"/>, or null.</summary>
    /// <exception cref="CliUsageException">It is not such a number.</exception>
    public long? Number(string name, long minimum = 1) => Value(name) is not { } text
        ? null
        : long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= minimum
            ? number
            : throw new CliUsageException($"'--{name}' takes a whole number of at least {minimum}, not '{text}'.");
}
