# Glossary

| Term | Definition |
|---|---|
| **Agent** | A workflow built on the canvas from nodes and edges that combines models, retrieval, tools and logic to perform a task. Also the name of the canvas node that lets a model reason and call tools. |
| **Agentic retrieval** | A retrieval mode in which an agent plans, searches and reads over several steps before answering, as opposed to a single retrieval. |
| **Artifact** | A structured knowledge product built by knowledge compilation: tree, page index, mind map, graph, timeline, wiki or skills. |
| **Assistant (chat assistant)** | A configured question-answering application over selected datasets. |
| **Blueprint** | The planned topic and page structure produced before wiki pages are written. |
| **Canvas** | The visual editor for agents and ingestion pipelines. |
| **Capability (model)** | What a model can do: chat, embedding, rerank, vision, speech-to-text, text-to-speech, OCR, video understanding, decision. |
| **Capability (plugin)** | A feature a plugin declares so the platform can adapt, for example server-side fusion in a search store. |
| **Channel** | A binding between a published assistant or agent and a messaging platform. |
| **Checkpoint** | A saved state of a workflow run from which it can resume. |
| **Chunk** | The unit of indexed knowledge: a passage of a document with its position, metadata and enrichments. |
| **Citation** | A link from a sentence of an answer to the chunk that supports it. |
| **Claim** | An atomic statement extracted from content with its verbatim evidence and source chunk. |
| **Compilation template / template group** | The rules for producing one artifact type, and a bundle of such templates used by a pipeline's Compiler stage. |
| **Conformance suite** | The shared automated tests every implementation of a port must pass. |
| **Connector** | A plugin that reads content from an external system. |
| **Conversation** | One thread of messages with a chat assistant. |
| **Data source** | A configured connection to an external system through a connector. |
| **Dataset** | A collection of documents processed with one configuration and searched with one embedding model. |
| **Document** | One source file inside a dataset. |
| **Effort level** | Low, Medium, High or Ultra: the budget of steps, tool calls and tokens for agentic retrieval. |
| **Embed token** | A signed, expiring token that allows public use of exactly one published assistant, agent or search app. |
| **Embedding** | A numeric vector representing text, used for semantic search. |
| **Enrichment** | Model-generated additions to chunks: keywords, questions, tags, summaries, metadata. |
| **Fusion** | Combining results of full-text and vector search into one ranking. |
| **Generation (index)** | One complete indexed version of a document; re-parse builds a new generation and switches to it atomically. |
| **Hybrid retrieval** | Retrieval that combines full-text and vector search. |
| **Ingestion** | Turning a document into indexed chunks by running a pipeline. |
| **Instance (provider instance)** | One set of credentials and endpoint for a model provider. |
| **Knowledge compilation** | Building structured artifacts from chunks with a language model. |
| **Link (data-source link)** | A binding between a data source and a dataset with a sync schedule. |
| **MCP** | Model Context Protocol, an open protocol for exposing tools and data to models. |
| **Memory** | A store of what assistants and agents learn across conversations: raw, semantic, episodic and procedural items. |
| **Naive mode** | Single retrieval followed by answer generation. |
| **Node** | One step on the canvas. |
| **Parent-child chunks** | Small child chunks used for matching, each belonging to a larger parent chunk returned as context. |
| **Pipeline (ingestion pipeline)** | The graph of stages that processes a document: Parser, Chunker, Transformer, Compiler, Indexer. |
| **Plugin** | A replaceable implementation of a port. |
| **Port** | A published contract through which the platform reaches an external dependency or processing step. |
| **Prune** | Removing documents whose source item no longer exists. |
| **Rerank** | Re-scoring retrieval candidates with a dedicated relevance model. |
| **Retrieval priority** | A per-dataset score added to relevance when several datasets are searched together. |
| **Run** | One execution of an agent or pipeline. |
| **Sandbox** | The isolated environment in which user or model-written code runs. |
| **Search app** | A search-style application over datasets with optional summary, related searches and mind map. |
| **Session** | The conversational state of an agent across runs. |
| **Sharing scope** | Private (creator only) or Workspace (all members by role). |
| **Similarity threshold** | The minimum relevance a retrieved chunk must reach. |
| **Skills** | A navigable, summarised directory of a dataset for agents; also reusable instruction packages attachable to agents. |
| **Template (chunking)** | A built-in parsing and chunking method for a kind of document. |
| **Thinking mode** | The retrieval behaviour chosen per message: Naive or Agentic. |
| **Tool** | A function an agent can call. |
| **Top N** | The number of chunks returned or supplied to the model. |
| **Transformer** | The pipeline stage that performs enrichment. |
| **Workflow host** | The port behind which workflow runs are executed, kept durable, suspended, resumed and recovered. The built-in host runs on PostgreSQL alone; Prism Workflow is an optional one. |
| **Workspace** | The tenancy boundary that owns resources, members, model configuration and usage. |
