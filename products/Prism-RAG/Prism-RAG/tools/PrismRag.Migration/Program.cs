// prismrag-migrate: imports an export of a deployment of the reference implementation into Prism-RAG through its API.
// The command tree is in MigrationCommand; the process passes its real console, environment and network.
using PrismRag.Migration;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    cancellation.Cancel();
};

return await MigrationCommand.RunAsync(args, MigrationEnvironment.FromProcess(), cancellation.Token);
