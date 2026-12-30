# Quick-start samples

**Level:** Beginner · **Status:** Rewritten for the context layer in C7.5; the .NET sample compiles against this build's client, the TypeScript sample type-checks against it, and the runs against a deployment (`QuickStartSampleTests`, end-to-end tier, and `GeneratedClientSmokeTests`, release tier) need PostgreSQL in Docker

Each sample uploads a document to a dataset, waits for its ingestion, prints the passages that `POST /rag/v1/retrieval` ranks for a question about it, and streams the cited answer of `POST /rag/v1/answers`, in at most 30 lines. Each reads the deployment's address from `PRISM_RAG_URL` and an API key from `PRISM_RAG_API_KEY`, and takes the dataset's id and the file to upload.

Make the key with the tenant's first key ([quick start](../quickstart.md), step 5) or with `prism-rag key create --name quickstart --scope datasets:write`, and keep it out of the code: a `write` scope includes reading, which retrieval and answers need.

| Sample | Client | Run |
|---|---|---|
| [`dotnet/quickstart.cs`](dotnet/quickstart.cs) | `PrismAI.RAG.Client` (NuGet), .NET 11 | `dotnet run quickstart.cs -- <dataset-id> <file>` |
| [`typescript/quickstart.ts`](typescript/quickstart.ts) | `@prismrag/client` (npm), Node.js 22.18 or later | `npm install @prismrag/client`, then `node quickstart.ts <dataset-id> <file>` |
| [`python/quickstart.py`](python/quickstart.py) | `prismrag-client` (PyPI), Python 3.9 or later | `pip install prismrag-client`, then `python quickstart.py <dataset-id> <file>` |

Nothing is released yet, so build the client packages from the source before running a sample: `./build.ps1 pack` for the .NET and npm packages and `./build.ps1 python-client` for the Python wheel ([Client libraries](../guide/apis-sdks-and-cli.md#client-libraries)). The package names in the table are those a release publishes them under.

```sh
export PRISM_RAG_URL=http://localhost:8080
export PRISM_RAG_API_KEY=<your-api-key>
dotnet run quickstart.cs -- <dataset-id> handbook.pdf
```

The .NET sample is a file-based program: its first line names the package, so no project file is needed. It reaches retrieval and answers through the generated API (`client.V1.Retrieval`, and `client.PostEventsAsync` for the answer's event stream). The TypeScript sample runs as it is on Node.js, which strips its types; it uses the typed client for retrieval and the helper `answers.ask` for the answer. The Python client is generated from the API description by `./build.ps1 python-client`, so its class and method names follow the description's tags and operation names (`RetrievalApi.retrieve`, `AnswersApi.answer`).

## Related

- [Quick start](../quickstart.md) · [APIs, clients and the CLI](../guide/apis-sdks-and-cli.md) · [Answers and citations](../guide/answers-and-citations.md)
