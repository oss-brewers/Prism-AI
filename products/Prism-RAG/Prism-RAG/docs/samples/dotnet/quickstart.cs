#:package PrismAI.RAG.Client@0.1.0
// Upload a document, wait for its ingestion, and ask an assistant about it. Run with
// PRISM_RAG_URL and PRISM_RAG_API_KEY set: dotnet run quickstart.cs -- <dataset-id> <assistant-id> <file>
using PrismRag.Client;

var (dataset, assistant, file) = (args[0], args[1], args[2]);
using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri(Environment.GetEnvironmentVariable("PRISM_RAG_URL")!),
    ApiKey = Environment.GetEnvironmentVariable("PRISM_RAG_API_KEY"),
});

var uploaded = await client.Datasets.UploadFileAsync(dataset, file, new UploadOptions { AutoParse = true });
var document = await client.Documents.WaitForIngestionAsync(dataset, uploaded.Id!);
Console.WriteLine($"{document.Name}: {document.Status}, {document.Stats?.Chunks} chunks");

await foreach (var answer in client.Assistants.AskAsync(assistant, $"What does {document.Name} say?"))
{
    if (answer.Kind == AssistantEventKind.Content)
    {
        Console.Write(answer.Text);
    }
}

Console.WriteLine();
