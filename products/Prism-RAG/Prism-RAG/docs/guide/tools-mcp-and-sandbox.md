# Tools, MCP and sandbox

**Level:** Intermediate → Advanced · **Status:** Partly available — the tool framework, the built-in tools and tool credentials (WP-6.8), the MCP client (WP-6.9), the code sandbox (WP-6.10) and their settings pages (WP-6.16) are built, in review, release R3; the Execute SQL tool arrives with WP-8.10 (R4), skills with WP-10.6 (R5).

## In short

**Tools** let an agent do things besides writing text: search a dataset, search the web, fetch a page, call an API, run a calculation, send an email. You pick which tools each Agent node may use, and the model decides when to call them. Tools can also come from any external **MCP server**, an open standard many products already speak. Code that an agent or a Code node runs is executed in a locked-down **sandbox**, never inside Prism-RAG itself.

## Key ideas

| Idea | What it means |
|---|---|
| **Tool** | A named function with a description and a JSON Schema for its parameters, which a model can call. It declares the credentials it needs and whether it has **side effects** (changes something in the world). |
| **Tool catalogue** | All tools available in the workspace, assembled from tool plugins and registered MCP servers. |
| **Tool credential** | A secret (an API key, a password) stored per workspace, encrypted, and referenced **by name** from agents, so exports never contain it. |
| **MCP** | The Model Context Protocol: a standard by which AI applications discover and call tools hosted by an MCP **server**. Prism-RAG is an MCP **client** (this page) and an MCP **server** (see [APIs, SDKs and the CLI](apis-sdks-and-cli.md#mcp-server-external-retrieval-and-outbound-webhooks)). |
| **Sandbox** | An isolated environment that runs Python or JavaScript with no access to platform secrets or the internal network, and with hard limits. |
| **SSRF** | Server-side request forgery: tricking a server into calling internal addresses. All outbound tool traffic is guarded against it. |
| **Approval** | A tool can require a person to approve each call before it runs. |

## Built-in tools

*Available — WP-6.8 (in review), unless noted.* Their names in an Agent node's settings: `search_datasets`, `web_search`, `web_fetch`, `send_email`, `execute_code`, `execute_sql`; the HTTP request and Code steps are nodes of their own (see the [node reference](../reference/nodes.md)).

| Tool | What it does |
|---|---|
| Dataset retrieval | Searches datasets; results are registered for citations, like chat passages |
| Web search | Through pluggable providers: at least two ship, one of them needing no key |
| Web page fetch / extract | Fetches a page and extracts its main content |
| Wikipedia, arXiv, PubMed, GitHub search | Public research sources |
| HTTP request | Method, URL, headers, query and body templates, timeout, retries, response parsing, size cap |
| Execute SQL | `execute_sql` (plugin `tools.sql`, WP-8.10): one query (`SELECT`, or `WITH` … `SELECT`) against the database of a credential of kind `database`, whose value is `{"provider": "postgresql" or "mysql", "connectionString": "…"}`. Anything that writes is refused before it runs, and the query runs in a read-only transaction that is rolled back, which stops a write a function hides; `maxRows` (at most 1,000, 100 by default) and `timeoutSeconds` (at most 60, 15 by default) are its settings. The answer holds the columns, the rows, whether they were cut, and a Markdown table; never the connection string. Give the database a user that may only read |
| Code execution | Runs code in the [sandbox](#code-sandbox) |
| Email send (SMTP) | Marked as having side effects and requiring approval by default |
| Current time, calculator | Trivial built-ins |

### Agentic retrieval tools

*Available — WP-7.1 (in progress).* The tools the agentic chat mode investigates with (FR-RET-050), which an Agent node may be given as well, each with the datasets it reads in its settings: `grep_chunks` (a case-insensitive regular expression, at most 30 passages in reading order), `search_keyword_chunks` and `search_semantic_chunks` (one to five queries, ranked by keywords or by meaning alone; offered only when the search store runs that search), `search_metadata` (documents whose metadata meets conditions, without content), `list_chunks` (one to twenty passages of a document in full, with their neighbours and the document's chunk count), `think` (a note to plan with) and `run_script` (a short JavaScript calculation with no access to the documents, the host or the network, stopped after 100,000 statements, two seconds or 32 MiB).

Every passage they return is shown under the number the answer cites it by, `[ref=n]`, and documents under short handles (`d1`, `d2`…) that a later call passes as `doc_scope` or `doc_id`; no internal identifier reaches the model.

Further tools (financial data, translation, weather, scholarly search, crawlers) are optional plugins, unscheduled (FR-TOOL-003, P3). To write your own, see [Agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md).

### Using tools in an agent

1. In an **Agent** node, choose tools from the catalogue and individual tools of registered MCP servers. A tool can also be a step on its own with the **Tool** node.
2. Store any secrets a tool needs as **tool credentials** (Settings → Tool credentials), then pick them by name in the tool's settings.
3. Optionally mark tools as **requiring approval**. When the model proposes a call, the run pauses with the call for a person to approve or reject; a rejection is reported to the model and the run continues (FR-AGT-045, P2: the approval wrapper is built in WP-6.8, the requirement is in release R4's scope).
4. Set a **tool timeout** per node.

### Safety rules

- **Outbound HTTP** from every tool, node and connector goes through a guarded client that resolves the destination and blocks private, loopback, link-local and cloud-metadata addresses (such as `169.254.169.254`) unless the operator allow-lists them, re-checking after redirects (FR-TOOL-005).
- **Credentials** are revealed only to the tool, only for the run, and never placed in prompts, run state, events or logs.
- **Results** are treated as untrusted data: delimited in the prompt as data, size-capped, reduced when large, with credential values redacted.
- **Loop guard**: repeated identical calls (same tool and arguments) stop after a configurable count, and the model is told why.
- **Re-runs after a crash**: tools with side effects receive an idempotency key (run, node, step, call), or the run asks for confirmation instead of repeating them.

## MCP client

*Available — WP-6.9, WP-6.16 (in review).*

Register external MCP servers per workspace from **MCP servers** in the navigation (`/settings/mcp`, FR-TOOL-010): give a name, the transport, the address (or, for stdio, the command and its arguments) and, if the server needs one, an authorization header, then **Register**. **Test** connects and lists the server's tools. Secrets go in **Tool credentials** (`/settings/credentials`), where a value is written or replaced but never shown again.

| Setting | Options |
|---|---|
| Transport | Streamable HTTP, SSE; **stdio** only where the operator allows it, with a command allow-list |
| URL | Checked by the SSRF guard |
| Authentication | None, or static headers stored as secrets (P1); OAuth 2.1 where the server supports it (FR-TOOL-011, P2) |
| Per tool | Timeout; approval required or not |

You can list, **test**, import and export server definitions, and see each server's tools. Selected tools appear in the Agent node's tool selector and are called like built-in tools. Connections are pooled per workspace and server and reconnect with backoff; the tool list is cached and refreshed when the server announces a change.

## Code sandbox

*Available — WP-6.10 (in review). An operator task: see also [Administration](administration.md#designed-not-yet-built) and [Security hardening](../operate/security-hardening.md).*

Code nodes, the code-execution tool and the calculation tool of agentic retrieval run code through the sandbox port; nothing written by a user or a model runs in a Prism-RAG process (FR-TOOL-020).

| Guarantee | Detail |
|---|---|
| Languages | Python and JavaScript |
| Isolation | No access to platform secrets or the internal network; code attempting to read host files or reach internal addresses fails |
| Limits | CPU, memory, time (default **30 seconds**) and output size |
| Packages | Optional allow-list |
| Files | In and out as attachments |

**Providers** are plugins chosen by the operator (FR-TOOL-021):

| Provider | Design | Release |
|---|---|---|
| `sandbox.container` (the default when enabled) | A pool of short-lived containers per language, from images pinned by digest; no network by default; read-only root filesystem; non-root user; CPU, memory, process and time limits; files through a temporary volume | R3 |
| `sandbox.remote` | The **remote sandbox protocol**: `POST /execute` with code, language, limits and file references, returning the result, output and files, so executors can run on separate infrastructure | R3 |
| Hosted sandbox services, SSH host | Optional plugins | P3; no work package yet |

The operator selects the provider with `PrismRag:Plugins:Sandbox:Provider` (or leaves it unset or `none`), and from R3 configures and tests it in the admin console (`/admin/sandbox`, FR-ADM-004); switching provider needs no agent change.

**Setting it up.** Enable the provider's plugin and select it, for example for containers:

```json
{
  "PrismRag": {
    "Plugins": {
      "Load": { "Enabled": [ "sandbox.container" ] },
      "Sandbox": { "Provider": "container" }
    }
  }
}
```

The container provider needs a container runtime the host can reach; the remote provider needs the executor's address and its key. The Standard Compose deployment ships an executor, `prismrag/sandbox-executor`, in its `sandbox` profile: it runs each program as an unprivileged user in a folder of its own under the request's time and memory limits, on a network with no route to the backend or the internet (see [Deployment profiles](../operate/deployment-profiles.md)). A platform administrator can also choose the provider, give its settings and test it from `/api/v1/admin/sandbox`; a test runs a small program in each language and reports what happened.

**When no sandbox is configured**, Code nodes and code tools are unavailable and the UI says why (FR-TOOL-022), following the rule that a fixable configuration gap is explained rather than hidden.

The calculation tool of agentic retrieval uses a separate in-process interpreter restricted to scripts with no host objects, no I/O, and statement, time and memory limits, so it needs no sandbox.

## Skills

*Designed — WP-10.6 (release R5, P3).* Reusable instruction packages (instructions, resources, scripts) stored in the file manager as skill spaces, indexed and searchable, and attachable to agents so the model can discover and load one only when the task needs it (FR-TOOL-030).

## Reference

### Designed routes

| Route | Purpose | Work package |
|---|---|---|
| `/catalog/tools` | The tool catalogue with JSON Schemas for forms | WP-6.3 |
| `/tool-credentials` | Named tool credentials | WP-6.8 |
| `/tool-credentials/{id}:test` | Tests a credential with the plugin that knows its kind, such as a database connection | WP-8.10 |
| `/mcp-servers` (CRUD), `…:test`, `…/tools`, `…:import`, `…:export` | MCP server registrations | WP-6.9 |
| `/admin/sandbox` (providers, schema, configuration, `:test`) | Sandbox administration | WP-6.10 |

### Conformance kits

Every tool, web-search provider and sandbox provider must pass its kit: `TCK-TOOL` (schema validity, argument validation, SSRF guard use, no credential in results), `TCK-WEBSEARCH`, `TCK-SANDBOX` (result capture, limits, isolation, file exchange). See [Conformance kits](../extending/conformance-kits.md).

### Requirements by release

| Release | Requirements |
|---|---|
| R3 | FR-TOOL-001, 002, 004, 005, 010, 020…022; FR-AGT-020, 021, 030; FR-ADM-004 |
| R4 | FR-TOOL-011; FR-AGT-022, 045 |
| R5 | FR-TOOL-030 |
| Unscheduled | FR-TOOL-003; the P3 sandbox providers of FR-TOOL-021 |

## Related

- [Agents and workflows](agents-and-workflows.md) · [Retrieval and search](retrieval-and-search.md#agentic-retrieval) · [Agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md) · [Security hardening](../operate/security-hardening.md)
- Requirements: [FR-TOOL](../../../product/02-functional-requirements.md#16-tools-mcp-and-sandbox-fr-tool)
- Design: [tools](../../../design/04-ai-runtime-agent-framework.md#8-tools), [Model Context Protocol](../../../design/04-ai-runtime-agent-framework.md#9-model-context-protocol), [code sandbox](../../../design/04-ai-runtime-agent-framework.md#10-code-sandbox)
- Work packages: WP-6.8 to 6.10 in [Phase 6](../../../implementation/07-phase-6-agents-and-workflows.md)
