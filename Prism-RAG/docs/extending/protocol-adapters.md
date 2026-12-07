# Protocol adapters: A2A, AG-UI, Responses and declarative workflows

**Level:** Intermediate → Advanced · **Status:** Available (WP-10.6, release R5); every adapter is off until a deployment enables it

## In short

Prism-RAG's own API runs published agents through the run routes (`/api/v1/agents/{agentId}/runs`) and the OpenAI-compatible chat completions (`agent/{id}`). Four optional adapters open the same agents to other ecosystems:

| Adapter | What it gives | How it is enabled | Packages |
|---|---|---|---|
| Agent-to-Agent (`adapters.a2a`) | Each published agent is an A2A agent: a card for discovery and JSON-RPC tasks | A dynamic plugin, listed in `PrismRag:Plugins:Load:Enabled` | Agent Framework's A2A hosting, **preview** |
| AG-UI (`adapters.agui`) | Each published agent answers the AG-UI protocol, a run as a stream of events | A dynamic plugin, listed in `PrismRag:Plugins:Load:Enabled` | Agent Framework's AG-UI hosting, **preview** |
| Responses-style endpoint | `POST /openai/v1/responses` for published agents, with reasoning and tool-call items | `PrismRag:Adapters:Responses:Enabled = true` | None beyond the host |
| Declarative workflows (`adapters.declarative`) | Converts an agent canvas to the framework's declarative workflow YAML and back | Compiled in; listed in `PrismRag:Plugins:Load:Enabled` | `Microsoft.Agents.AI.Workflows.Declarative`, stable |

Every adapter answers only an authenticated caller who may run the agent: a signed-in member, or an API key with the scope `agents:run`. A run through an adapter is the caller's own run of the agent's **published** version, recorded in the caller's session and metered like any other run. The routes of the A2A and AG-UI adapters live under `/api/v1/agents/{agentId}/…`, so the API's security headers, rate limits and concurrency limits apply to them; a route that runs an agent counts as **inference** (`ratelimit.inference_per_minute`, `ratelimit.inference_concurrency_per_workspace`).

## Agent-to-Agent

| Route | Purpose |
|---|---|
| `GET /api/v1/agents/{agentId}/a2a/.well-known/agent-card.json` | The agent card: name, description, the address to call, streaming, and the bearer scheme |
| `POST /api/v1/agents/{agentId}/a2a` | The JSON-RPC binding: `SendMessage`, `SendStreamingMessage`, `GetTask`, `CancelTask` |

Each message is a **task**: submitted, working, then completed with the answer as its artifact `answer` (in chunks when the client streams), or `input-required` when the agent's run waits for a person (the task's message names the request and the route that answers it), or failed with the run's reason. Messages that share an A2A `contextId` continue one session of the caller's. Tasks and sessions are kept in memory, scoped to the caller, the workspace and the agent, and are lost when the API host restarts. A client that asks for `returnImmediately` gets its answer once the run has ended.

```csharp
using var http = new HttpClient();
http.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);
var card = await new A2ACardResolver(new Uri($"{baseUrl}/api/v1/agents/{agentId}/a2a"), http, "a2a/.well-known/agent-card.json").GetAgentCardAsync();
var client = new A2AClient(new Uri(card.SupportedInterfaces[0].Url), http);
var task = (await client.SendMessageAsync(new SendMessageRequest { Message = new Message { MessageId = "m1", Role = Role.User, Parts = [Part.FromText("What are the opening hours?")] } })).Task;
```

Settings, under `PrismRag:Plugins:Catalogue:adapters.a2a` (checked when the host starts):

| Setting | Default | Meaning |
|---|---|---|
| `ProviderOrganization` | `Prism-RAG` | The organisation the cards name as provider; 1 to 200 characters |
| `ProviderUrl` | none | An absolute URL the cards give for the provider |
| `CardMaxAgeSeconds` | `300` | How long a client may keep a card (`Cache-Control: private, max-age`); 0 to 86,400 |

## AG-UI

`POST /api/v1/agents/{agentId}/ag-ui` takes an AG-UI `RunAgentInput` and answers with server-sent events: `RUN_STARTED`, the answer as `TEXT_MESSAGE_START`, `TEXT_MESSAGE_CONTENT` and `TEXT_MESSAGE_END`, then `RUN_FINISHED`; a run that fails ends with `RUN_ERROR`. The last user message is the run's question. Each AG-UI run is a run in a session of its own: the agent does not read the history the client sends.

## Responses-style endpoint

`POST /openai/v1/responses` answers published agents, given as `model: "agent/{id}"`, with the scope `chat:use` (and `agents:run` for the agent). `input` is the question as text, or input items whose last is the user's message; `conversation_id` continues a session, as in the chat completions. The response's `output` holds the run's items in order: `reasoning` items with the model's reasoning, `function_call` and `function_call_output` items for the tools the agent called, and the `message` with the answer. `status` is `completed`, `incomplete` (`incomplete_details.reason: waiting_for_input`, when the run waits for a person) or `failed`. With `stream: true` the same arrives as the Responses event stream (`response.created`, `response.output_item.added`, `response.output_text.delta`, `response.reasoning_summary_text.delta`, `response.output_item.done`, `response.completed`), each event numbered by `sequence_number`, then `data: [DONE]`. A model that is not an agent, `tools`, or a field the endpoint does not know is refused in the OpenAI error shape.

## Declarative workflows

| Route | Body | Answer |
|---|---|---|
| `POST /api/v1/agents/declarative:export` | `{ "canvas": … }`, an agent's draft or version canvas | `{ "yaml": "…", "issues": [ … ] }` |
| `POST /api/v1/agents/declarative:import` | `{ "yaml": "…" }`, at most 1 MiB | `{ "canvas": …, "issues": [ … ] }` |

Both only convert: an imported canvas becomes an agent through the agent routes (create the agent, then save the draft). The canvas stays the storage format (ADR-010). The supported subset is a conversation that runs one step after another:

| Canvas | Declarative workflow |
|---|---|
| Begin, conversational, without greeting or form | the trigger `OnConversationStart` |
| Message with a text | `SendActivity` |
| Variable assigner whose changes are `set` | one `SetVariable` a change |
| Await response with a question and no form | `Question` into `Local.<node>_answer`, asked as text |
| `{{sys.query}}`, `{{conv.x}}`, `{{ask.answer}}` | `System.LastMessage.Text`, `Local.x`, the question's variable (`{…}` in texts, `=…` in values) |

Everything else is left out and listed in `issues`, each with the node or action, the construct and the reason: another node type or action kind (an Agent node, `InvokeAzureAgent`, `ConditionGroup`, `GotoAction`, containers), a branch or a cycle, a setting without a counterpart (attachments, memories, a greeting), a template with filters or tags, and a Power Fx expression beyond a reference or a literal. The exported YAML is one the framework's `DeclarativeWorkflowBuilder` builds.

## Installing the A2A and AG-UI adapters

The two adapters depend on pre-release packages, which no host compiles in (`build/PreviewAdapters.txt`). A deployment adds them as dynamic plugins ([Configuration and loading](configuration-and-loading.md)):

1. Publish the adapter: `dotnet publish src/Adapters/PrismRag.Adapters.A2A -c Release -o plugins/adapters.a2a` (or `PrismRag.Adapters.AgUi` into `plugins/adapters.agui`).
2. Beside the assemblies, write `plugin.json`: `{"id":"adapters.a2a","assembly":"PrismRag.Adapters.A2A.dll"}`.
3. Set `PrismRag:Plugins:Load:DynamicDirectory` to the folder that holds `plugins/`, and add to `PrismRag:Plugins:Load:AllowList` the SHA-256 of every assembly of the folder that the host does not have itself: the start-up error names each file and its hash.
4. Add the id to `PrismRag:Plugins:Load:Enabled` and restart the API host.

The declarative adapter is compiled in: step 4 alone enables it.

## Related

- [Port reference](port-reference.md#protocoladapter--iendpointmodule) — the `ProtocolAdapter` port.
- [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md) — the OpenAI-compatible API.
- [Skill spaces](../guide/skill-spaces.md) — skills an Agent node loads on demand.
- [Security hardening](../operate/security-hardening.md) — rate-limit classes and headers.
- ADR-029 in [design 09](../../../design/09-architecture-decision-records.md) — why the adapters are plugins, and the preview ones load dynamically.
