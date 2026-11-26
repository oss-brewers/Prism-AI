# What is Prism-RAG?

**Level:** Beginner · **Status:** The platform core is available now; the knowledge and agent features described here are designed and arrive from release R1 onwards (see [What works today](../current-status.md))

## In short

Prism-RAG lets an organisation ask questions of its own documents and get answers it can check. It reads your files, breaks them into well-formed passages, and indexes them for search. When someone asks a question, it finds the passages that matter and gives them to a language model. The model writes an answer, and every claim links back to the page and passage it came from. On top of that you can build agents: multi-step workflows that search, call tools, run code and ask a person for approval. You run it yourself, on your own servers or cloud, and you can swap out any part of it.

## The problem it solves

Language models such as GPT, Gemini, Llama or Mistral write fluent answers, but they know nothing about *your* contracts, manuals, tickets or policies. Ask them anyway and they may invent a plausible answer. Pasting whole documents into a chat does not scale, and nobody can verify the result.

Teams that try to build an assistant over their own documents keep running into the same problems:

1. **Extraction quality decides answer quality.** Pulling plain text out of a scanned, multi-column PDF loses the tables, the headings and the reading order. No clever prompt recovers them.
2. **One way of splitting documents does not fit all.** A contract, a product manual, a FAQ sheet and a price list need different rules.
3. **Answers must be verifiable.** People will not act on an answer they cannot trace to a source.
4. **Hard questions need more than one search.** "Compare our 2024 and 2025 travel policies" needs planning and several lookups.
5. **Knowledge goes stale.** Content lives in other systems (shared drives, wikis, mailboxes) and must be kept in sync, deletions included.
6. **Assistants turn into workflows.** Real use cases need branching, tools, code, approvals and chat-platform integration.
7. **Lock-in is expensive.** Model vendors and databases change faster than applications do.
8. **.NET organisations had no native option.** Platforms in this category are written for Python or Go operations teams.

Prism-RAG is designed to answer each of these.

## What "RAG" means

**RAG** stands for *retrieval-augmented generation*: before the model *generates* an answer, the platform *retrieves* relevant passages from your content and *augments* the model's instructions with them. The model is told to answer only from those passages and to cite them.

```mermaid
flowchart LR
    subgraph Once["Once per document (ingestion)"]
        D[Your document] --> P[Parse:<br/>text, tables, layout]
        P --> C[Chunk:<br/>split into passages]
        C --> E[Embed:<br/>turn passages into vectors]
        E --> I[(Search index)]
    end
    subgraph Each["Every question (retrieval and generation)"]
        Q[Question] --> R[Retrieve:<br/>keyword + meaning search]
        I --> R
        R --> G[Generate:<br/>model answers from passages]
        G --> A[Answer with citations]
    end
```

- **Parsing** turns a file into structured text: paragraphs, headings, tables, figures, page positions.
- **Chunking** cuts the text into passages (*chunks*) small enough to search and to fit in a model's context, while keeping their meaning.
- **Embedding** turns each chunk into a list of numbers (a *vector*) that captures its meaning, so that "annual leave" can match "holiday entitlement".
- **Retrieval** finds the best chunks for a question. Prism-RAG uses *hybrid* retrieval: keyword search and meaning (vector) search, combined.
- **Generation** gives the question and the chunks to a language model, which writes the answer and cites the chunks it used.

The [core concepts](core-concepts.md) page explains each of these in more depth.

## What Prism-RAG adds

| Principle | What it means for you |
|---|---|
| **Quality in, quality out** | Layout-aware PDF parsing with OCR and table recognition, a choice of chunking *templates* for different kinds of documents, and chunks you can inspect and correct by hand |
| **Evidence first** | Answers come from retrieved content, each sentence cites the passage that supports it, and the assistant says so when your content does not hold the answer |
| **Everything is a plugin** | Models, search stores, file storage, queues, parsers, chunkers, connectors, chat channels, tools and sandboxes sit behind stable contracts with shared test suites. You can replace any of them, or write your own in C# |
| **Small to start, large to grow** | The smallest deployment is one application container and one PostgreSQL database. The same build scales out to separate workers and specialised stores |
| **Explainable and observable** | Every chunk, retrieval score, model call, tool call and workflow step can be inspected and is traced |
| **Secure and tenant-safe** | Workspaces are isolated from each other in the application *and* in the database; secrets are encrypted; every privileged action is audited |
| **API first** | Everything the web client does goes through the public, versioned API, so your own software can do it too |
| **Proven by tests** | Behaviour is specified as automated tests, with coverage, mutation and retrieval-quality gates that fail the build |

## What you can build with it

The product specification describes the platform through *journeys*, end-to-end tasks a real person performs:

| Journey | Who | What happens | Release |
|---|---|---|---|
| **First cited answer in fifteen minutes** | Operator, knowledge engineer | Start the platform with one command, create the administrator, connect a model provider, upload five files, check the chunks, test retrieval, and ask an assistant a question that comes back with citations | R1 |
| **Fixing a hard document** | Knowledge engineer | Re-parse a scanned report with layout analysis, choose a better template, correct a chunk by hand, and see retrieval improve | R2 |
| **Building a support agent** | Assistant builder | Assemble an agent on the canvas from retrieval, a model, tools and a human-approval step; test it, publish it, embed it on a website | R3 |
| **Embedding answers in a product** | Application developer | Call the REST or OpenAI-compatible API from your own application, or embed a widget | R1–R3 |
| **Keeping knowledge current** | Knowledge engineer, workspace administrator | Connect a data source (a shared drive, a wiki) that syncs on a schedule, including deletions | R4 |
| **A question that needs investigation** | End user | Ask a multi-part question; an agent plans, runs several searches, reads, and answers with citations | R4 |
| **Operating the platform** | Operator | Deploy, upgrade, scale, monitor and back up | R3 |
| **Proving isolation** | Security officer | Show that no workspace can see another's data, with audit evidence | R3 |

The full journeys are in [User journeys and UX](../../../product/04-user-journeys-and-ux.md).

## Who it is for

| Role | Uses Prism-RAG to… |
|---|---|
| **Knowledge engineer** | Ingest documents reliably, tune parsing and chunking, fix bad chunks, verify retrieval |
| **Assistant builder** | Build chat assistants and workflows without writing code and publish them to users and chat platforms |
| **Application developer** | Embed retrieval and assistants into products through the APIs; write custom tools and plugins in C# |
| **Platform operator** | Deploy, upgrade, scale, monitor and back up the platform, and control cost |
| **Workspace administrator** | Manage members, model providers, sharing and usage |
| **End user** | Ask questions and get trustworthy, cited answers quickly, in the web client, an embedded widget or a chat platform |
| **Security and compliance officer** | Verify isolation, auditability, data handling and access control |

## What it is not

- **Not a model host.** It calls model endpoints, cloud APIs or local servers such as Ollama or vLLM. It does not train or serve large language models. The only models it runs itself are small ONNX models for layout analysis and OCR.
- **Not a data warehouse or BI tool.** Structured data can be searched and queried with questions, but not used for reporting.
- **Not a document management system of record.** It keeps copies for processing and search; your source systems stay authoritative.
- **Not a general no-code application builder.** The canvas builds AI workflows, not arbitrary business applications.
- **No bundled billing.** Usage is metered and exported; invoicing is up to you.

## How it is built, in one paragraph

Prism-RAG is one .NET 10 application divided into twelve modules with enforced boundaries, a *modular monolith*. It runs in different *roles*: an API host for all web traffic, worker hosts for background work such as ingestion, and a supervised child process for native parsing code. All agent and workflow execution, including ingestion pipelines, runs on **Microsoft Agent Framework**, and every model is reached through **`Microsoft.Extensions.AI`**. External dependencies sit behind **ports** with **plugin** implementations. **PostgreSQL** is the only mandatory dependency: it is the relational store, the default search store (`pgvector` plus full-text search) and the default queue. The web client is a React single-page application that uses only the public API. Read the [system overview](../architecture/system-overview.md) for the full picture.

## Where to go next

- [Core concepts](core-concepts.md): workspaces, datasets, chunks, embeddings, assistants, agents, plugins, explained one by one
- [Run it locally](run-locally.md): start the current build on your machine
- [What works today](../current-status.md): what you can use now and what is coming
- [Vision and scope](../../../product/01-vision-and-scope.md): the product's goals, non-goals and success metrics
