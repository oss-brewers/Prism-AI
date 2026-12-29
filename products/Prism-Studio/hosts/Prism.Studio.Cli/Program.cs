// The prism-studio command line (T12.1): the command tree is in CommandTree; the process passes its real console, environment and network.
using Prism.Studio.Cli;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    cancellation.Cancel();
};

return await CommandTree.RunAsync(args, CliEnvironment.FromProcess(), cancellation.Token);
