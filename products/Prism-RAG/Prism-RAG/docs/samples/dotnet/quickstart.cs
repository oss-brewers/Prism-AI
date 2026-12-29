#:package PrismAI.RAG.Client@1.0.0
// Upload a document, wait for its ingestion, retrieve passages and ask for a cited answer. Run with
// PRISM_RAG_URL and PRISM_RAG_API_KEY set: dotnet run quickstart.cs -- <dataset-id> <file>
using System.Text.Json;
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

var (dataset, file) = (args[0], args[1]);
using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri(Environment.GetEnvironmentVariable("PRISM_RAG_URL")!),
    ApiKey = Environment.GetEnvironmentVariable("PRISM_RAG_API_KEY"),
});

var uploaded = await client.Datasets.UploadFileAsync(dataset, file, new UploadOptions { AutoParse = true });
var document = await client.Documents.WaitForIngestionAsync(dataset, uploaded.Id!);
Console.WriteLine($"{document.Name}: {document.Status}, {document.Stats?.Chunks} chunks");

var question = $"What does {document.Name} say?";
var found = await client.V1.Retrieval.PostAsync(new RetrievalRequest { Question = question, Datasets = new UntypedArray([new UntypedString(dataset)]) });
found?.Chunks?.ForEach(chunk => Console.WriteLine($"{chunk.Relevance:F2} {chunk.DocumentName} p.{string.Join(',', chunk.Pages ?? [])}"));

var ask = new AnswerHttpRequest { Question = question, Datasets = new UntypedArray([new UntypedString(dataset)]), Stream = true };
await foreach (var item in client.PostEventsAsync("/rag/v1/answers", ask))
{
    if (item.Event == "content.delta") Console.Write(JsonDocument.Parse(item.Data).RootElement.GetProperty("text").GetString());
}

Console.WriteLine();
