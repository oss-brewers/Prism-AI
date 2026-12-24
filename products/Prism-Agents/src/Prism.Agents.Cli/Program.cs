using System.Collections;
using Prism.Agents.Cli;

// The tool's process: the console and the environment are read here, and nowhere else (design 01, section 3, rule 9, keeps the library off
// both). Ctrl+C cancels the command in flight.
#pragma warning disable RS0030 // The command-line tool is the one program of Prism-Agents that writes to the console.
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value, StringComparer.OrdinalIgnoreCase);
return await PrismAgentsCli.RunAsync(args, Console.Out, Console.Error, environment, cancel.Token);
#pragma warning restore RS0030
