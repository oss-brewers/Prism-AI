# @prismrag/client

The TypeScript client of the Prism-RAG API, for browsers and Node.js 22 or later: the types of every route, generated
from the API's OpenAPI description, a typed fetch client, a reader of server-sent events, and helpers for the common
tasks of an integration (FR-API-031). The Prism-RAG web client is built on it.

```sh
npm install @prismrag/client
```

## Connect

Create an API key in the web client or with `prism-rag key create`, and keep it in configuration or an environment
variable: never in the code. A key belongs to one workspace; a session's caller names one with `workspace`.

```ts
import { createPrismRag } from '@prismrag/client';

const prism = createPrismRag({ baseUrl: 'https://rag.example.com', apiKey: process.env.PRISM_RAG_API_KEY });

const { data } = await prism.api.GET('/rag/v1/datasets');
```

`prism.api` is the typed client of every route (`openapi-fetch`); an answer that is not a success throws an `ApiError`
with its status, its stable `code` and its `traceId`. `createPrismRagClient` makes the typed client alone.

## Upload a document and wait for its ingestion

`datasets.upload` sends a file in parts through a resumable upload session. A part that fails is sent again, after the
session says whether it arrived; when the parts cannot be sent, an `UploadInterruptedError` names the session, and an
upload of the same file with `uploadId` sends only the parts the deployment lacks.

```ts
const uploaded = await prism.datasets.upload('<dataset-id>', file, file.name, { autoParse: true });
const document = await prism.documents.waitForIngestion('<dataset-id>', uploaded.id);
```

`waitForIngestion` resolves with the document when its ingestion succeeded, and rejects with an `IngestionFailedError`
carrying the failed run's stage and error when it failed or was cancelled.

## Ask a question

`answers.ask` asks a question of one or more datasets through `POST /rag/v1/answers` and yields the events of the
answer as they arrive. Comparing an event's name narrows its data to that event's.

```ts
for await (const event of prism.answers.ask({ question: 'How long is annual leave?', datasets: ['<dataset-id>'] })) {
  if (event.event === 'content.delta') {
    process.stdout.write(event.data.text);
  } else if (event.event === 'answer.completed') {
    console.log(event.data.citations, event.data.sources);
  }
}
```

The events are `retrieval.completed` (the passages found and included, and the sources the answer cites by number),
`reasoning.delta`, `content.delta`, `citations`, `answer.revised` (the answer check replaced the text shown so far),
`usage`, `answer.completed` and `error` (a problem document); `AnswerEventDataMap` gives the data of each. Nothing of an
answer is stored, so a dropped answer is asked again rather than resumed. `streamEvents` reads any other stream of the
API, such as a dataset's progress, and resumes it with `Last-Event-ID` when its connection drops.

## Quick start

`docs/samples/typescript/quickstart.ts` in the repository uploads a document, waits for its ingestion and asks about it
in 22 lines: `node quickstart.ts <dataset-id> <assistant-id> <file>`, with `PRISM_RAG_URL` and `PRISM_RAG_API_KEY` set.

## Licence

Apache-2.0.
