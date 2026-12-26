# prismrag-client

The Python client of the [Prism-RAG](https://github.com/oss-brewers/Prism-RAG) API, generated from its OpenAPI
description for each release (FR-API-031).

```sh
pip install prismrag-client
```

It needs Python 3.9 or later. Its dependencies are `urllib3`, `pydantic`, `python-dateutil` and `typing-extensions`.

## Quick start

Create an API key in the web client or with `prism-rag key create`, and keep it in an environment variable: never in
the code.

```python
import os
import prismrag_client as prism

configuration = prism.Configuration(host=os.environ["PRISM_RAG_URL"], access_token=os.environ["PRISM_RAG_API_KEY"])
with prism.ApiClient(configuration) as client:
    for dataset in prism.KnowledgeApi(client).list_datasets().items:
        print(dataset.id, dataset.name)
```

A key belongs to one workspace. A session's caller chooses one with the `X-Workspace-Id` header
(`client.set_default_header("X-Workspace-Id", "<workspace-id>")`).

## Streams

An answer of an assistant and a run of an agent arrive as server-sent events. Ask for the raw response with the
`*_without_preload_content` method and read it with `prismrag_client.events.stream_events`:

```python
from prismrag_client.events import stream_events

request = prism.CompletionRequest(question="How long is annual leave?", stream=True)
answer = prism.ConversationsApi(client).create_completion_without_preload_content("<assistant-id>", request)
for event in stream_events(answer):
    if event.event == "content.delta":
        print(event.data.get("text") or "", end="", flush=True)
```

The events and their data are listed in the API's documentation (product document 05, section 4). The whole quick
start, which uploads a document, waits for its ingestion and asks about it, is `docs/samples/python/quickstart.py`
in the repository.

## Licence

Apache-2.0.
