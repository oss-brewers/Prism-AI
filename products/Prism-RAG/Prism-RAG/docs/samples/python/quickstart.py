# Upload a document, wait for its ingestion, and ask an assistant about it. Run with PRISM_RAG_URL and
# PRISM_RAG_API_KEY set, after pip install prismrag-client: python quickstart.py <dataset-id> <assistant-id> <file>
import hashlib, os, sys, time

import prismrag_client as prism
from prismrag_client.events import stream_events

dataset, assistant, path = sys.argv[1:4]
configuration = prism.Configuration(host=os.environ["PRISM_RAG_URL"], access_token=os.environ["PRISM_RAG_API_KEY"])
with prism.ApiClient(configuration) as client:
    knowledge = prism.KnowledgeApi(client)
    data = open(path, "rb").read()
    upload = knowledge.create_upload(dataset, prism.CreateUploadRequest(file_name=os.path.basename(path), size=len(data)))
    knowledge.put_upload_part(dataset, upload.id, 1, data)
    document = knowledge.complete_upload(dataset, upload.id, prism.CompleteUploadRequest(sha256=hashlib.sha256(data).hexdigest(), auto_parse=True))
    while document.status not in ("succeeded", "failed", "cancelled"):
        time.sleep(1)
        document = knowledge.get_document(dataset, document.id)
    print(f"{document.name}: {document.status}, {document.stats.chunks} chunks")

    question = prism.CompletionRequest(question=f"What does {document.name} say?", stream=True)
    answer = prism.ConversationsApi(client).create_completion_without_preload_content(assistant, question)
    for event in stream_events(answer):
        if event.event == "content.delta":
            print(event.data.get("text") or "", end="", flush=True)
    print()
