# Chat assistants

**Level:** Beginner → Advanced · **Status:** Designed — assistants, conversations, streamed answers with citations and the chat UI arrive with WP-4.5 to WP-4.10 (release R1); multi-turn optimisation and the retrieval settings of R2 with WP-5.10 (R2), which passes the last 6 turns of the conversation to retrieval; attachments, feedback export and publishing with WP-6.14 (R3); agentic mode with WP-7.2 and web search, speech, related questions and model comparison with WP-7.11 (R4). Nothing on this page can be used yet.

## In short

A **chat assistant** answers questions from the datasets you give it, in a chat window, and shows where each statement came from. You set it up once — which model it uses, which datasets it searches, how it should behave — and then anyone allowed can hold **conversations** with it. Answers stream in as they are written, and each cited sentence links to the exact passage and page it came from. Later releases let you put an assistant on a public web page and reach it from other software.

## Key ideas

| Idea | What it means |
|---|---|
| **Assistant** | A configured chat: a chat model, generation settings, a system prompt, datasets and retrieval settings. Private to its creator unless shared (FR-ID-023). |
| **Conversation** | One thread of messages with one assistant; it keeps the history that follow-up questions rely on. |
| **System prompt** | The standing instructions for the model. Its `{knowledge}` placeholder is where retrieved passages go. |
| **Variable** | A named value in the prompt supplied with each request, such as a customer's plan; it can be required or optional. |
| **Citation** | A link from a sentence of the answer to the chunk that supports it. |
| **Thinking mode** | **Naive**: one retrieval, then the answer. **Agentic**: an agent investigates in several steps first (R4). |
| **Reasoning** | Some models "think" before answering; Prism-RAG keeps that text apart from the answer and shows it collapsed. |

## Creating an assistant

*Designed — WP-4.6, WP-4.10 (R1).* From **Chat → New assistant** (or `prismrag assistant create`, or `POST /assistants`). Assistants can also be listed, viewed, updated, **duplicated** and deleted (FR-CHAT-001).

| Setting | Notes | Requirement |
|---|---|---|
| Name, avatar, description | | FR-CHAT-001 |
| Chat model | Any enabled chat model; the workspace default when none is chosen. See [Model providers](model-providers.md) | FR-CHAT-001 |
| Generation parameters | A preset — **Precise**, **Balanced** or **Creative** — or manual values: temperature, top-p, presence penalty, frequency penalty, maximum output tokens | FR-CHAT-002 |
| Opening greeting | Shown at the start of a conversation | FR-CHAT-001 |
| Datasets | Any number, all with the same embedding model; none at all makes a plain model chat with no retrieval call (FR-CHAT-020) | FR-CHAT-001 |
| System prompt | With `{knowledge}` for the retrieved passages (a warning, not an error, when it is missing and datasets are set) and variables | FR-CHAT-003 |
| Variables | Each with a key and an optional flag; a missing required variable is rejected before the model is called | FR-CHAT-003 |
| Retrieval settings | Every [retrieval knob](retrieval-and-search.md#the-knobs): threshold, keyword weight, candidates, Top N, rerank, filters, cross-language, keyword analysis | FR-CHAT-004 |
| Empty response | A fixed reply when retrieval finds nothing usable; no model call is made. When unset, the model answers without context | FR-CHAT-005 |
| Multi-turn optimisation | Rewrites "And the second one?" into a self-contained question before retrieval (R2) | FR-CHAT-006 |
| Citations | On or off | FR-CHAT-007 |

The exact temperature and other values of the three presets are not given in the specifications; they are set by WP-4.6.

## Chatting

*Designed — WP-4.7, WP-4.8, WP-4.10 (R1).*

- **Streaming**: the answer appears as it is written, with reasoning in a separate, collapsed panel, and a **stop** control while it streams. Stopping ends generation within 1 second (FR-CHAT-010).
- **Conversations**: create, list, rename (titled automatically from the first exchange), delete singly or in bulk; delete one question-and-answer pair; **regenerate** the last answer; **edit and resend** the last question (FR-CHAT-014).
- **Feedback**: thumbs up or down with an optional comment, stored per message (FR-CHAT-015); export per assistant as CSV arrives with WP-6.14 (R3).
- **Rendering**: Markdown, tables, highlighted code, mathematics and diagrams. Model output is sanitised before rendering, so script in an answer never runs (FR-CHAT-021).
- **Thinking mode** beside the message box, for an assistant with datasets: **Naive** by default, or **Agentic** with an effort level (FR-CHAT-011; WP-7.2). An agentic answer shows its steps while it investigates. The mode is recorded on the message. See [Agentic retrieval](retrieval-and-search.md#agentic-retrieval).

### What happens when you send a question

1. If the assistant has no datasets, retrieval is skipped. If it has datasets but retrieval finds nothing and an empty response is set, that text is returned without calling the model.
2. Retrieval runs with the assistant's settings.
3. The request is fitted to the model's context window (FR-CHAT-009): the system prompt, then history (most recent turns first, whole turns only, at most 30 % of the input budget), then passages in rank order until the budget is reached. Nothing ever exceeds the model's limit; what was dropped is recorded.
4. Passages are numbered and placed in `{knowledge}`. The model is told to cite them and that their content is reference material, not instructions.
5. The answer streams; citations are computed; the exchange, its references and its usage are saved together.

## Citations

*Designed — WP-4.5, WP-4.8 (R1).*

Answers carry structured citations linking sentences to chunks: document, page, position and score (FR-CHAT-007). Hovering a citation shows the passage; clicking opens the source at the right page (with the region highlighted from R2).

How they are made (FR-CHAT-008):

| Stage | What happens |
|---|---|
| **A — markers** | The model writes markers such as `[ID:3]`. A marker is kept only if it points at a passage actually supplied in this turn, and is attached to the sentence it ends. |
| **B — similarity** | Factual sentences still without a citation (skipping code, tables and sentences under 5 tokens) are compared with every supplied passage by `0.9 × cosine + 0.1 × keyword similarity`. Passages at or above a threshold τ, and within 99 % of the sentence's best match, are attached. τ starts at 0.63 and is multiplied by 0.8 while no passage qualifies, down to 0.3. |
| **Limit** | At most 4 citations per sentence. |

Stage B costs one embedding call per answer and can be turned off per assistant. The stored answer has no markers; citations are a separate structure:

```json
{ "citations": [ { "start": 128, "end": 211, "sources": [1, 3] } ],
  "sources":   [ { "id": 1, "kind": "corpus", "chunkId": "…", "documentId": "…", "documentName": "…",
                   "datasetId": "…", "pages": [12], "positions": [ … ], "score": 0.81, "sourceUrl": null } ] }
```

Clients that want inline markers (the OpenAI-compatible API by default) get `[n]` re-inserted at the end of each span.

## Publishing and embedding

*Designed — WP-6.14 (release R3).*

An assistant can be **published** as a public page and as an embeddable **widget** for your own website (FR-CHAT-019). Both are protected by an [embed token](workspaces-and-accounts.md#embed-tokens) for that one assistant, which works only from the origins you allow; the widget is blocked elsewhere. Visitors' conversations are kept apart by an anonymous visitor id. See [Embedding widgets](apis-sdks-and-cli.md#embedding-widgets).

## Web search, voice, related questions and comparison

*Built — WP-7.11 (R4).*

- **Web search** (FR-CHAT-012). An assistant's settings name a web search provider (`webSearch`: the provider's plugin id from `GET /web-search-providers`, the results per message, 1 to 10, and its key when it needs one). The key is kept in the secret store and never shown: the assistant says only `hasApiKey`, and a key left out keeps the one kept for the same provider. The chat shows a **Search the web too** switch only for such an assistant; a message with `webSearch: true` asks the provider the question, and its results become sources of kind `web`, numbered after the passages of the datasets and cited apart, each with its address. A failed search answers from the datasets alone, with the reason in `retrieval.completed`'s `note`. The agentic mode searches the datasets only.
- **Voice** (FR-CHAT-016). The microphone button records a question, which the workspace's speech-to-text model transcribes into the box (`POST /speech/transcriptions`). With **Read answers aloud** on, an answer has a **Read aloud** button; the text-to-speech model's audio streams from `POST /speech/synthesis` as it is produced.
- **Related questions** (FR-CHAT-017). With **Suggest related questions** on, the assistant's chat model is asked for three follow-ups after each answer; they arrive as the `related.questions` event, after `citations`, and show as buttons that ask them. A suggestion that fails is left out.
- **Model comparison** (FR-CHAT-018). The **Compare models** page sends one question to up to three chat models side by side; each column streams its own answer, and nothing is stored. A completion takes `chatModel` for this, a chat model the workspace has, and `store: false`.

## More features, by release

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| **Attachments** (FR-CHAT-013) | Attach images (for vision models) or documents to a message; documents are parsed on the fly and used only in that conversation, never added to a dataset | WP-6.14 (R3) |
| **Web search** (FR-CHAT-012) | A per-message toggle, shown only when the assistant has a web search; web results are cited separately as `web` sources | Built — WP-7.11 (R4); see below |
| **Voice** (FR-CHAT-016) | Text-to-speech playback of answers (audio starts before synthesis completes) and voice input by transcription, when those models are configured | Built — WP-7.11 (R4); see below |
| **Related questions** (FR-CHAT-017) | Three suggested follow-ups after an answer; clicking sends one | Built — WP-7.11 (R4); see below |
| **Model comparison** (FR-CHAT-018) | One question to up to three model configurations side by side, streaming independently | Built — WP-7.11 (R4); see below |
| **OpenAI-compatible access** (FR-API-010) | `model: "assistant/{id}"` on `/openai/v1/chat/completions` | WP-4.9 (R1); see [APIs, SDKs and the CLI](apis-sdks-and-cli.md#openai-compatible-api) |
| **Channels** | Bind a published assistant to Teams, Slack, Discord and others | WP-8.6, 8.7 (R4); see [Data sources and channels](data-sources-and-channels.md#chat-channels) |

## Reference

### Designed API

| Route | Purpose | Work package |
|---|---|---|
| `GET`, `POST /assistants`; `GET`, `PUT` (with `If-Match`), `DELETE /assistants/{id}`; `POST /assistants/{id}:duplicate` | Assistants | WP-4.6 |
| `GET`, `POST`, `DELETE` (bulk) `/assistants/{id}/conversations`; `GET`, `PATCH`, `DELETE …/conversations/{cid}` | Conversations | WP-4.7 |
| `DELETE …/messages/{mid}`; `PUT …/messages/{mid}/feedback` | Delete an exchange; feedback | WP-4.7 |
| `POST /assistants/{id}/completions` (SSE or JSON by `stream`); `POST …/completions:cancel` | Ask; cancel. A client that disconnects cancels generation | WP-4.8 |
| `/api/v1/public/assistants/{id}`, `…/completions`, `…/conversations` | Public, with an embed token | WP-6.14 |
| `POST /speech/transcriptions` (the recording as the body; `?model=`, `?language=`); `POST /speech/synthesis` (`text`, `model`, `voice`, `mediaType`; the audio streamed) | Speech | WP-7.11 |
| `GET /web-search-providers` | The web search providers an assistant may use | WP-7.11 |

API keys need the `chat:use` scope.

### Stream events

| Event | Carries |
|---|---|
| `message.started` | Conversation id, message id, mode (naive or agentic), effort |
| `retrieval.completed` | The query used, counts, per-document aggregates |
| `progress` | A readable step (agentic mode) |
| `reasoning.delta` | Reasoning text |
| `content.delta` | Answer text |
| `citations` | Sentence spans → sources (chunk id, document id, name, page, positions, score, source URL) |
| `usage` | Input, output, cached and reasoning tokens |
| `message.completed` | Finish reason, the full message, references |
| `error` | Problem details |

Every event's data carries `schemaVersion`; reconnect with `Last-Event-ID` to receive only later events.

### Context budget

```
inputBudget     = C − O − safetyMargin        // C: context window, O: max output; margin 5 % of C, 10 % with the fallback tokenizer
historyBudget   = min(30 % of inputBudget, tokens(history))
knowledgeBudget = inputBudget − promptTokens − historyBudget − tokens(question)
```

### The CLI

*Available (WP-9.4, awaiting review).* `prismrag assistant list|get|create|delete|ask`; `ask <assistant> <question…>` prints the answer as it arrives and then the conversation to continue with `--conversation`. See [APIs, SDKs and the CLI](apis-sdks-and-cli.md#the-prismrag-cli).

## Related

- [Retrieval and search](retrieval-and-search.md) · [Agents and workflows](agents-and-workflows.md) · [Memory](memory.md) · [APIs, SDKs and the CLI](apis-sdks-and-cli.md) · [AI runtime](../architecture/ai-runtime.md)
- Requirements: [FR-CHAT](../../../product/02-functional-requirements.md#13-chat-assistants-fr-chat); journey J1 in [user journeys](../../../product/04-user-journeys-and-ux.md#1-journeys)
- Design: [chat completion](../../../design/06-retrieval-and-rag.md#12-chat-completion-naive-mode), [citations](../../../design/06-retrieval-and-rag.md#13-citations)
- Work packages: WP-4.5 to 4.10 in [Phase 4](../../../implementation/05-phase-4-retrieval-and-chat.md); WP-6.14 in [Phase 6](../../../implementation/07-phase-6-agents-and-workflows.md); WP-7.2, 7.11 in [Phase 7](../../../implementation/08-phase-7-knowledge-depth.md)
