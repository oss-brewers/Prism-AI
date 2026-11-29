// The supervised child process for native document processing (design document 05, section 5.3). Standard input and
// output carry the protocol alone, so anything a library writes to the console is sent to standard error, with the logs.
using PrismRag.ParserHost;

using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
Console.SetOut(Console.Error);

return await ParserHostApplication.RunAsync(args, input, output, CancellationToken.None);
