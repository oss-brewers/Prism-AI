# Upload a document, wait for its ingestion, retrieve passages and ask for a cited answer. Run with PRISM_RAG_URL and
# PRISM_RAG_API_KEY set, after pip install prismrag-client: python quickstart.py <dataset-id> <file>
import hashlib, os, sys, time

import prismrag_client as prism
from prismrag_client.events import stream_events

dataset, path = sys.argv[1:3]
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

    question = f"What does {document.name} say?"
    found = prism.RetrievalApi(client).retrieve(prism.RetrievalRequest(question=question, datasets=[dataset]))
    for chunk in found.chunks:
        print(f"{chunk.relevance} {chunk.document_name} p.{','.join(str(page) for page in chunk.pages)}")

    request = prism.AnswerHttpRequest(question=question, datasets=[dataset], stream=True)
    for event in stream_events(prism.AnswersApi(client).answer_without_preload_content(request)):
        if event.event == "content.delta":
            print(event.data.get("text") or "", end="", flush=True)
    print()
