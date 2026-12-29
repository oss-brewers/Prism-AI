# Changes from the moved code

Much of Studio began as code of Prism-RAG's pre-release: the canvas and its validator, the agents and their tools, chat, channels and identity. Where Studio's version behaves differently from the code it came from, this record says what changed and why. It is drawn from the deviations log of Studio's implementation plan (`design/Prism-Studio/implementation/STATUS.md`, section 5), which keeps the full history with dates.

## Designs and the canvas

| What changed | Why |
|---|---|
| Documents are of schema version 2.0. A 1.0 document (Prism-RAG's canvas or pipeline) is upgraded when it is opened or imported; a pipeline's nodes become a context design whose routes start at its dataset, and an agent of 1.0 becomes an agent design with the default model, marked for the checklist | Studio's designs have four kinds, and a context layer's lanes are not a 1.0 pipeline's |
| A document hashes the same however it was read: `x-ui` data is left out at every depth, and so are members a reader fills in when they are absent (an empty configuration, a variable's type of `string`, a port's default) | A draft read and saved without a change was seen as changed, and saves conflicted for nothing |
| The template renderer allows only `if`, `unless`, `for`, `case`, `raw` and `comment`, and stops after 10,000 steps. The moved renderer allowed every tag but those that read files, `assign` and `capture` among them, and ran 100,000 steps | A template is evaluated on the server for every run: a smaller language is easier to check and cannot run away |
| The editor and the server validate alike: a body's sources are its entries (CNV-208 when a single-scope body has several), CNV-406 for a reference to another branch of a parallel step, CNV-407 when a whole reference's type does not fit its field, CNV-205 for a Start inside a body | The moved editor and server disagreed, so a design could look clean and fail to publish |
| The workspace's policy is a pass of the validator (CNV-601 to CNV-608), run when a draft is validated and published | Policy was checked only at run time, after a design was live |
| An iteration runs each item as a child run, as before, with its parallelism and its handling of an item's error set on the node | Kept from the moved code; now described by the node's descriptor so the editor offers the settings |

## Agents, tools and guardrails

| What changed | Why |
|---|---|
| An agent runs in Prism-Agents from a published plan, with every reference pinned; Studio has no agent loop of its own | One place runs agents, with one governance |
| Secrets are redacted by Studio before anything is logged or traced, and the HTTP tool source also removes a credential from an answer that echoes it | A tool's answer could carry its own credential back into a transcript |
| A guardrail that blocks the input refuses the run at its start (`guardrail.blocked`) | That is Prism-Agents' behaviour, which Studio now follows |
| `injection.detect` judges the input and the arguments of tool calls; the personal-data patterns are kept as a guardrail's patterns, not as a redactor | Prism-Agents has no stage for a tool's result, so injected text is caught when it would leave in a call |
| The web tools: `web_search` talks to a SearXNG-style JSON service, `web_page` extracts a page's main text itself, `execute_sql` reads PostgreSQL only | The moved tools depended on Prism-RAG's search providers and HTML parser, and on another database engine |
| An HTTP request node's allowed hosts are checked at publication (CNV-608) and at run time against the workspace's policy | The runtime reads no module, so the policy reaches it through the host |

## Chat, apps and channels

| What changed | Why |
|---|---|
| A conversation is a session of an app of kind `chat`, and every turn is a governed run of the app's live version. Prism-RAG's assistants became chat apps | Apps serve published versions, so a change reaches people only when it is made live |
| Embedding uses a token in the path (`/api/v1/public/apps/{token}`), refused from origins it does not list; an invalid token is `studio.auth.required`. The feedback CSV export is not kept | The browser cannot send a bearer header from an embedding page; feedback is in the usage and the transcripts |
| The OpenAI-compatible endpoint serves apps only: embeddings and raw model targets are gone, and a model that is not an app is `model_not_found` | Every call goes through an app's governance; models are Prism Gateway's |
| Channels: one plug-in carries the five platforms; buttons are links to the inbox rather than approve and reject callbacks; incoming attachments are dropped; a group conversation shares one session | A decision is made where it is audited, in the inbox; attachments wait for a safe path |
| Attachments refused or too large answer `studio.attachment.refused` and `studio.attachment.too_large` | Studio's own codes, with words and a next step |

## Identity and workspaces

| What changed | Why |
|---|---|
| Error codes are `studio.*`, each with a title, a detail and a next step | One catalogue of codes across Studio ([error codes](reference/errors.md)) |
| The routes are the web client's: `/auth/options`, sign-in that answers the person or asks for the second factor, `/auth/mfa`, `/auth/forgot-password`, `/auth/oidc/{provider}`, `/me` with the session's expiries | Studio's web client is new, written to its own contract |
| The registration mode is a setting (`Prism:Studio:Identity:Registration`), not a run-time change | It is the deployment's decision, made once |
| API keys and embed tokens are Studio's own, and the key ring is in PostgreSQL, encrypted by the deployment's key | Every instance must read the same keys, and a container keeps nothing |
| Prism-RAG's personal workspaces and the events that fed them are not kept | A Studio workspace is made on purpose and has an owner |
| Memberships, groups and grants are stored by Studio's workspaces module; a group's role and a grant on one resource are new | Studio's permissions are per workspace and per resource |

## Operations

| What changed | Why |
|---|---|
| Usage is read from Prism Gateway's ledger; an unpriced cost stays unknown instead of zero | The models left Prism-RAG with their usage |
| The workspace's export is a package of its solutions, catalogue (without secrets), policy and retention | It is made of the same solution packages a builder moves |
