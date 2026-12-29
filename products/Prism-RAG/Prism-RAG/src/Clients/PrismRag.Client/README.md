# PrismRag.Client

The .NET client of the Prism-RAG API: every route of the API, generated from its OpenAPI description, and a hand-written
convenience layer for the common tasks of an integration (FR-API-031).

```sh
dotnet add package PrismAI.RAG.Client
```

## Connect

Create an API key over the API or with `prism-rag key create`, and keep it in configuration or an environment variable:
never in the code. A key acts in its tenant, as the subject that made it; a token of the deployment's identity provider
works the same way.

```csharp
using PrismRag.Client;

using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri("https://rag.example.com"),
    ApiKey = Environment.GetEnvironmentVariable("PRISM_RAG_API_KEY"), // <your-api-key>
});

var datasets = await client.V1.Datasets.GetAsync();
```

`client.V1` is the generated API: one request builder per route, such as `client.V1.Datasets["<dataset-id>"].Stats.GetAsync()`.
A refusal surfaces as a `Problem`, whose `Describe()` gives its detail, its stable code and its trace id. `client.Http` is the
`HttpClient` underneath, with the same credential and retries.

## Upload a document and wait for its ingestion

`Datasets.UploadAsync` sends a file in parts through a resumable upload session. A part that fails is sent again, after the
session says whether it arrived; when the parts cannot be sent, an `UploadInterruptedException` names the session, and an
upload of the same file with `UploadOptions.UploadId` sends only the parts the deployment lacks.

```csharp
var uploaded = await client.Datasets.UploadFileAsync("<dataset-id>", "handbook.pdf", new UploadOptions { AutoParse = true });
var document = await client.Documents.WaitForIngestionAsync("<dataset-id>", uploaded.Id!);
```

`WaitForIngestionAsync` answers the document when its ingestion succeeded, and throws an `IngestionFailedException` with
the failed run's stage and error when it failed or was cancelled.

## Retrieve and ask

Retrieval and answers are routes of the generated API. `datasets` is a JSON array without an item type in the description,
which Kiota gives as `UntypedNode`: build it as an `UntypedArray` of `UntypedString`. `PostEventsAsync` reads an answer
streamed as server-sent events; it is not retried or resumed, since nothing of an answer is stored.

```csharp
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client.Generated.Models;

var datasets = new UntypedArray([new UntypedString("<dataset-id>")]);
var found = await client.V1.Retrieval.PostAsync(new RetrievalRequest { Question = "How long is annual leave?", Datasets = datasets });

var ask = new AnswerHttpRequest { Question = "How long is annual leave?", Datasets = datasets, Stream = true };
await foreach (var item in client.PostEventsAsync("/rag/v1/answers", ask))
{
    if (item.Event == "content.delta")
    {
        Console.Write(System.Text.Json.JsonDocument.Parse(item.Data).RootElement.GetProperty("text").GetString());
    }
}
```

Without `Stream`, `client.V1.Answers.PostAsync` answers the whole `AnswerResponse`: the text, its citations and sources.

## Samples

`docs/samples/dotnet/quickstart.cs` in the repository uploads a document, waits for its ingestion, retrieves passages and
streams a cited answer in 30 lines; run it with `dotnet run quickstart.cs -- <dataset-id> <file>` and `PRISM_RAG_URL` and
`PRISM_RAG_API_KEY` set.

## Licence

Apache-2.0.
