using System.Text.Json;
using Spectre.Console;

namespace PrismRag.Cli;

/// <summary>How a command writes its result: tables for a person, or JSON for a program.</summary>
internal enum OutputFormat
{
    /// <summary>Tables and sentences.</summary>
    Table,

    /// <summary>One JSON document on standard output.</summary>
    Json,
}

/// <summary>Writes a command's result in the format asked for, and its messages to standard error.</summary>
internal sealed class CliOutput
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly CliEnvironment _environment;
    private readonly IAnsiConsole _console;

    public CliOutput(CliEnvironment environment, OutputFormat format)
    {
        _environment = environment;
        Format = format;
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(environment.Out),
            Ansi = environment.Interactive ? AnsiSupport.Detect : AnsiSupport.No,
            ColorSystem = environment.Interactive ? ColorSystemSupport.Detect : ColorSystemSupport.NoColors,
            Interactive = environment.Interactive ? InteractionSupport.Yes : InteractionSupport.No,
        });

        // Written to a file or a pipe, a table keeps each value on one line, whatever its width.
        if (!environment.Interactive)
        {
            _console.Profile.Width = 4096;
        }
    }

    public OutputFormat Format { get; }

    public IAnsiConsole Console => _console;

    /// <summary>Writes a result: the JSON of <paramref name="data"/>, or a sentence for a person.</summary>
    public void Result(object data, string sentence)
    {
        if (Format == OutputFormat.Json)
        {
            _environment.Out.WriteLine(JsonSerializer.Serialize(data, _json));
        }
        else
        {
            _environment.Out.WriteLine(sentence);
        }
    }

    /// <summary>Writes rows: their JSON, or a table with the columns given.</summary>
    public void Rows<T>(IReadOnlyList<T> rows, params (string Header, Func<T, string?> Value)[] columns)
    {
        if (Format == OutputFormat.Json)
        {
            _environment.Out.WriteLine(JsonSerializer.Serialize(rows, _json));
            return;
        }

        var table = new Table().Border(TableBorder.Simple);
        foreach (var (header, _) in columns)
        {
            table.AddColumn(header);
        }

        foreach (var row in rows)
        {
            table.AddRow([.. columns.Select(column => Markup.Escape(column.Value(row) ?? string.Empty))]);
        }

        _console.Write(table);
    }

    /// <summary>Asks a person for a secret, without echoing it.</summary>
    public string AskSecret(string prompt) => _console.Prompt(new TextPrompt<string>($"{prompt}:").Secret());

    /// <summary>Asks a person for a value.</summary>
    public string Ask(string prompt) => _console.Prompt(new TextPrompt<string>($"{prompt}:"));

    /// <summary>Asks a person to confirm; no is the default.</summary>
    public bool Confirm(string question) => _console.Confirm(question, defaultValue: false);

    /// <summary>Writes a message for a person to standard error, so that it never mixes with a result.</summary>
    public void Message(string message) => _environment.Error.WriteLine(message);
}
