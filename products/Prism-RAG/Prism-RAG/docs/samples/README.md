# Quick-start samples

**Level:** Beginner · **Status:** Available (WP-9.4, awaiting review)

Each sample uploads a document, waits for its ingestion and asks an assistant about it, streaming the answer, in at
most 30 lines (FR-API-031). Each reads the deployment's address from `PRISM_RAG_URL` and an API key from
`PRISM_RAG_API_KEY`: create the key in the web client or with `prismrag key create --name quickstart --scope
datasets:write --scope chat:use`, and keep it out of the code. Each takes the dataset's id, the assistant's id and the
file to upload.

| Sample | Client | Run |
|---|---|---|
| [`dotnet/quickstart.cs`](dotnet/quickstart.cs) | `PrismAI.RAG.Client` (NuGet), .NET 10 | `dotnet run quickstart.cs -- <dataset-id> <assistant-id> <file>` |
| [`typescript/quickstart.ts`](typescript/quickstart.ts) | `@prismrag/client` (npm), Node.js 22.18 or later | `npm install @prismrag/client`, then `node quickstart.ts <dataset-id> <assistant-id> <file>` |
| [`python/quickstart.py`](python/quickstart.py) | `prismrag-client` (PyPI), Python 3.9 or later | `pip install prismrag-client`, then `python quickstart.py <dataset-id> <assistant-id> <file>` |

```sh
export PRISM_RAG_URL=https://rag.example.com
export PRISM_RAG_API_KEY=<your-api-key>
dotnet run quickstart.cs -- <dataset-id> <assistant-id> handbook.pdf
```

The .NET sample is a file-based program: its first line names the package, so no project file is needed. The
TypeScript sample runs as it is on Node.js, which strips its types. The tests run them against a deployment of the
build: `QuickStartSampleTests` the .NET one, and `GeneratedClientSmokeTests` (release tier) the others, with the
packed npm package and the generated Python client installed in clean environments.

## Related

- [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md#client-libraries)
