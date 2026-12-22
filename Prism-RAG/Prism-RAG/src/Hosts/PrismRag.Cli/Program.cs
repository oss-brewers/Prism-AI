// The prismrag command-line tool: sign in to a deployment, choose a workspace, manage API keys, and administer it.
// The command tree is in CommandTree; the process passes its real console, environment and network.
using PrismRag.Cli;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    cancellation.Cancel();
};

return await CommandTree.RunAsync(args, CliEnvironment.FromProcess(), cancellation.Token);
