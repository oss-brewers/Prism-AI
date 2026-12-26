# PrismRag.Client

The .NET client of the Prism-RAG API: every route of the API, generated from its OpenAPI description, and a hand-written
convenience layer for the common tasks of an integration (FR-API-031).

```sh
dotnet add package PrismAI.RAG.Client
```

## Connect

Create an API key in the web client or with `prism-rag key create`, and keep it in configuration or an environment
variable: never in the code. A key belongs to one workspace; a session's caller names one with `Workspace`.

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
`HttpClient` underneath, with the same credential, workspace and retries.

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

## Ask an assistant

`Assistants.AskAsync` streams the answer as typed events (`AssistantEventKind`: started, retrieval, progress,
reasoning, content, citations, usage, completed, error). `CompleteAsync` takes a whole `CompletionRequest`, such as the
conversation to continue.

```csharp
await foreach (var item in client.Assistants.AskAsync("<assistant-id>", "How long is annual leave?"))
{
    if (item.Kind == AssistantEventKind.Content)
    {
        Console.Write(item.Text);
    }
}
```

## Run an agent

`Agents.RunAsync` runs an agent's published version and streams the run as typed events (`AgentRunEventKind`), until it
completes, fails, is cancelled or waits for a person (`IsFinal`). `StartRunAsync` takes a whole `StartRunRequest`.

```csharp
await foreach (var item in client.Agents.RunAsync("<agent-id>", "Where is order 1042?"))
{
    Console.WriteLine($"{item.Name} {item.NodeId} {item.Text}");
}
```

## Samples

`samples/quickstart.cs` in this package uploads a document, waits for its ingestion and asks about it in 25 lines; run it
with `dotnet run quickstart.cs -- <dataset-id> <assistant-id> <file>` and `PRISM_RAG_URL` and `PRISM_RAG_API_KEY` set.

## Licence

Apache-2.0.
